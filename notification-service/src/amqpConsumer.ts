import amqp, { type ChannelModel, type ConsumeMessage, type Options } from "amqplib";
import { log } from "./logger.ts";
import { asUuid, readNotification } from "./notification.ts";

// The exchange name is pinned by NotificationRequested's [MassTransit.EntityName("notification-requested")]
// attribute (NexusOps.Contracts/Messages/NotificationRequested.cs) rather than left to MassTransit's
// default CLR-type-derived naming — this is the one fixed, documented name a plain amqplib consumer
// binds against, with no need to reimplement MassTransit's internal naming convention in JavaScript
// (research.md Decision 9).
const EXCHANGE_NAME = "notification-requested";
const QUEUE_NAME = "notification-service.notification-requested";

// What this service cannot read goes here, for a person to look at: an exchange of its own and a queue of the
// same name, as MassTransit does for the .NET services. BusDeclarationCoverageTests compares these three names
// with the ones the service's broker rights are generated from.
const ERROR_QUEUE_NAME = "notification-service.notification-requested_error";

const RECONNECT_DELAYS_MS = [1000, 2000, 5000, 10000, 30000];

/** An attempt that is not receiving after this time has failed. */
const ATTEMPT_LIMIT_MS = 30_000;

/** The delays start again only after this much receiving, so a broker that drops each connection is not hammered. */
const STABLE_AFTER_MS = 30_000;

/** amqplib's limit for a server that accepts a connection and never answers. */
const CONNECT_TIMEOUT_MS = 5000;

/** A frozen broker closes nothing. amqplib notices it after two to three of these intervals. */
const HEARTBEAT_SECONDS = 10;

/** How many messages may wait for an acknowledgement, and so be delivered twice after a broken connection. */
const PREFETCH = 100;

type LossCause = "consumer-cancelled" | "channel-closed" | "connection-closed" | "acknowledge-failed" | "keep-failed";

export type Connect = (url: string, options: { timeout: number; clientProperties: Record<string, string> }) => Promise<ChannelModel>;

export interface NotificationConsumer {
  /**
   * Whether the broker has confirmed the subscription and it still exists. Being connected is not enough: when
   * the queue is deleted, the connection stays up and nothing arrives.
   */
  isReceiving(): boolean;
}

/**
 * Receives notifications for as long as the process runs. Whatever the broker does, it logs it, reports itself as
 * not receiving, and tries again with a growing delay, setting up everything it needs each time (feature 039).
 */
export function startNotificationConsumer(connectionString: string, connect: Connect = amqp.connect): NotificationConsumer {
  let receiving = false;
  let failures = 0;

  void (async () => {
    for (;;) {
      await runAttempt();
    }
  })();

  return { isReceiving: () => receiving };

  /** One connection with one channel. It returns when that connection has ended and the delay has passed. */
  async function runAttempt(): Promise<void> {
    let step = "connect";
    let receivingSince: number | undefined;
    let over = false;
    let finish!: (retryInMs: number) => void;
    const finished = new Promise<number>((resolve) => { finish = resolve; });

    /** The only way an attempt ends. Several events can report one failure; the first one counts. */
    const end = (cause: LossCause, error?: unknown): void => {
      if (over) {
        return;
      }

      over = true;
      receiving = false;
      clearTimeout(limit);
      if (receivingSince !== undefined && Date.now() - receivingSince >= STABLE_AFTER_MS) {
        failures = 0;
      }

      const retryInMs = RECONNECT_DELAYS_MS[Math.min(failures, RECONNECT_DELAYS_MS.length - 1)]!;
      if (receivingSince === undefined) {
        log("warn", "amqp-consumer.connect-failed", { step, error: describe(error) ?? cause, retryInMs, attempt: failures });
      } else {
        log("warn", "amqp-consumer.lost", { cause, error: describe(error), retryInMs });
      }

      failures++;
      finish(retryInMs);
    };

    const limit = setTimeout(
      () => end("connection-closed", new Error(`no answer within ${ATTEMPT_LIMIT_MS / 1000} s`)),
      ATTEMPT_LIMIT_MS);

    // The connection name shows in the broker log and the management UI's connection list, next to
    // the user, so a refused or dropped connection can be tied to this service (feature 028 FR-012).
    const connecting = connect(withHeartbeat(connectionString), {
      timeout: CONNECT_TIMEOUT_MS,
      clientProperties: { connection_name: "notification-service" },
    }).then((connection) => {
      // Before anything else: an error event that nobody listens to ends the process.
      connection.on("error", (error) => end("connection-closed", error));
      connection.on("close", (error) => end("connection-closed", error));
      return connection;
    });

    connecting.then(setUp).catch((error: unknown) => end("channel-closed", error));

    const retryInMs = await finished;
    await close(connecting);
    await new Promise((resolve) => setTimeout(resolve, retryInMs));

    async function setUp(connection: ChannelModel): Promise<void> {
      if (over) {
        return;
      }

      step = "open-channel";
      const channel = await connection.createConfirmChannel();
      channel.on("error", (error) => end("channel-closed", error));
      // When the connection closes, its channels report it first and without a reason. Waiting one turn lets the
      // connection's own event name the cause.
      channel.on("close", () => setImmediate(() => end("channel-closed")));
      channel.on("return", (returned) => {
        const { replyText } = returned.fields as { replyText?: string };
        end("keep-failed", new Error(`the copy was returned: ${replyText}`));
      });

      step = "declare-exchange";
      await channel.assertExchange(EXCHANGE_NAME, "fanout", { durable: true });
      step = "declare-queue";
      // No arguments, also in future: RabbitMQ refuses to declare an existing queue with different ones.
      await channel.assertQueue(QUEUE_NAME, { durable: true });
      step = "bind-queue";
      await channel.bindQueue(QUEUE_NAME, EXCHANGE_NAME, "");

      step = "declare-error-exchange";
      await channel.assertExchange(ERROR_QUEUE_NAME, "fanout", { durable: true });
      step = "declare-error-queue";
      await channel.assertQueue(ERROR_QUEUE_NAME, { durable: true });
      step = "bind-error-queue";
      await channel.bindQueue(ERROR_QUEUE_NAME, ERROR_QUEUE_NAME, "");

      step = "subscribe";
      await channel.prefetch(PREFETCH);
      await channel.consume(QUEUE_NAME, receive, { noAck: false });
      if (over) {
        return;
      }

      clearTimeout(limit);
      receivingSince = Date.now();
      receiving = true;
      log("info", "amqp-consumer.started", { exchange: EXCHANGE_NAME, queue: QUEUE_NAME, attempt: failures });

      function receive(message: ConsumeMessage | null): void {
        if (over) {
          return; // It cannot be acknowledged any more, so the broker delivers it again.
        }

        if (message === null) {
          end("consumer-cancelled"); // The broker's way to say that the queue is gone.
          return;
        }

        const result = readNotification(message.content);
        if (!result.readable) {
          keep(message, result);
          return;
        }

        const { correlationId, orderId, actionType, outcome, message: text } = result.notification;

        // The "simulated email" this feature's instructions call for — a structured log line
        // stands in for an actual send, per ROADMAP.md's "logs a simulated email — nothing more".
        log("info", "notification.logged", {
          correlationId,
          orderId,
          actionType,
          outcome,
          simulatedEmail: `Simulated email to ops@nexusops.example: ${text}`,
        });
        acknowledge(message);
      }

      /**
       * Sets an unreadable message aside. The original is acknowledged only when the broker has confirmed the copy.
       * Otherwise it stays in the queue. A dead-letter rule in the broker would lose it without a sign if the
       * queue for kept messages were missing (specs/039-notification-service/research.md, D1).
       */
      function keep(message: ConsumeMessage, { reason, correlationId, orderId }: { reason: string; correlationId: string | null; orderId: string | null }): void {
        // Not copied: a lifetime would delete the kept message, and the broker refuses another sender's name.
        const { expiration, userId, ...properties } = message.properties;
        const options: Options.Publish = {
          ...properties,
          headers: { ...properties.headers, "nexusops-reason": reason },
          persistent: true,
          mandatory: true, // Without a queue to go to, the copy comes back ("return") before it is confirmed.
        };

        try {
          channel.publish(ERROR_QUEUE_NAME, "", message.content, options, (error: unknown) => {
            if (error) {
              end("keep-failed", error);
            } else if (!over && acknowledge(message)) {
              log("error", "notification.kept", {
                reason,
                messageId: asUuid(properties.messageId),
                correlationId,
                orderId,
                queue: ERROR_QUEUE_NAME,
              });
            }
          });
        } catch (error) {
          end("keep-failed", error);
        }
      }

      function acknowledge(message: ConsumeMessage): boolean {
        try {
          channel.ack(message);
          return true;
        } catch (error) {
          end("acknowledge-failed", error);
          return false;
        }
      }
    }
  }
}

/** Closes the connection of an attempt and waits until it has ended, so that there is never a second one. */
async function close(connecting: Promise<ChannelModel>): Promise<void> {
  try {
    // An attempt to connect cannot be cancelled. If the connection still arrives, it is closed here and never used.
    await (await connecting).close();
  } catch {
    // There was none, or it is closed already.
  }
}

/** Added to the text, so that the rest of the address stays exactly as it was given. */
function withHeartbeat(connectionString: string): string {
  return `${connectionString}${connectionString.includes("?") ? "&" : "?"}heartbeat=${HEARTBEAT_SECONDS}`;
}

/** The text of an error. A refused connection to a name with several addresses has only a code. */
function describe(error: unknown): string | undefined {
  if (error === undefined) {
    return undefined;
  }

  return error instanceof Error ? error.message || String((error as NodeJS.ErrnoException).code ?? error.name) : String(error);
}
