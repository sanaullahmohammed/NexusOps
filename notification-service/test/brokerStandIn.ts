import { EventEmitter } from "node:events";
import type { Connect } from "../src/amqpConsumer.ts";

// A stand-in for amqplib's connect(). It raises the events that the real library raised in the trials with a
// real broker (specs/039-notification-service/research.md, the table "What amqplib reports"), in that order.

/** The steps of one attempt, by the names the service logs. */
export const STEPS = [
  "connect",
  "open-channel",
  "declare-exchange",
  "declare-queue",
  "bind-queue",
  "declare-error-exchange",
  "declare-error-queue",
  "bind-error-queue",
  "subscribe",
] as const;
export type Step = (typeof STEPS)[number];

/** What the broker does at a step. "silent" never answers. */
export type Behaviour = "ok" | "refuse" | "close-connection" | "silent";

/** What the broker does with a published copy. "hold" answers only when the test says so. */
export type CopyBehaviour = "confirm" | "return" | "refuse" | "hold";

type Properties = Record<string, unknown> & { headers?: Record<string, unknown> };
interface Delivery { content: Buffer; fields: { deliveryTag: number }; properties: Properties }
interface Copy { exchange: string; routingKey: string; content: Buffer; options: Record<string, unknown> }

const refusal = (step: string) => Object.assign(new Error(`Operation failed: 403 (ACCESS-REFUSED) at ${step}`), { code: 403 });
const channelClosed = () => Object.assign(new Error("Channel closed"), { name: "IllegalOperationError" });

export class BrokerStandIn {
  behaviour: (step: Step, attempt: number) => Behaviour = () => "ok";
  copies: CopyBehaviour = "confirm";
  /** Set to make close() wait until the test calls the returned release function. */
  holdClose = false;

  /** Everything the service asked for, in order. */
  readonly calls: string[] = [];
  readonly published: Copy[] = [];
  readonly acknowledged: number[] = [];
  readonly connectArguments: { url: string; options: Record<string, unknown> }[] = [];
  attempts = 0;
  open = 0;
  mostOpen = 0;

  current: StandInConnection | undefined;
  readonly heldCopies: (() => void)[] = [];
  readonly heldCloses: (() => void)[] = [];
  /** Settles a connect() that the behaviour "silent" left open. */
  lateConnect: (() => void) | undefined;
  private tag = 0;

  readonly connect = ((url: string, options: Record<string, unknown>) => {
    this.attempts++;
    this.calls.push("connect");
    this.connectArguments.push({ url, options });
    const succeed = () => {
      this.open++;
      this.mostOpen = Math.max(this.mostOpen, this.open);
      return (this.current = new StandInConnection(this, this.attempts));
    };
    switch (this.behaviour("connect", this.attempts)) {
      case "ok": return Promise.resolve(succeed());
      case "silent": return new Promise((resolve) => { this.lateConnect = () => resolve(succeed()); });
      default: return Promise.reject(new Error("Socket closed abruptly during opening handshake"));
    }
  }) as unknown as Connect;

  /** Delivers a message, or null as the broker does when it cancels the subscription. */
  deliver(content: string | Buffer | null, properties: Properties = {}): number {
    const consumer = this.current?.channel?.consumer;
    if (!consumer) throw new Error("nobody is subscribed");
    if (content === null) { consumer(null); return 0; }
    consumer({ content: Buffer.from(content), fields: { deliveryTag: ++this.tag }, properties });
    return this.tag;
  }
}

class StandInConnection extends EventEmitter {
  closed = false;
  channel: StandInChannel | undefined;
  readonly broker: BrokerStandIn;
  readonly attempt: number;

  constructor(broker: BrokerStandIn, attempt: number) {
    super();
    this.broker = broker;
    this.attempt = attempt;
  }

  async createConfirmChannel(): Promise<StandInChannel> {
    if (this.closed) throw new Error("Connection closed");
    this.channel = new StandInChannel(this);
    await this.channel.step("open-channel", "createConfirmChannel");
    return this.channel;
  }

  async close(): Promise<void> {
    if (this.closed) throw new Error("Connection closed (by client)");
    this.broker.calls.push("close");
    if (this.broker.holdClose) await new Promise<void>((resolve) => this.broker.heldCloses.push(resolve));
    this.end();
  }

  /** The broker closes the connection: the channel's close first, no error event, the reason with close. */
  closedByBroker(): void {
    this.end(new Error("Connection closed: 320 (CONNECTION-FORCED)"));
  }

  /** The heartbeat finds the broker silent: an error first. */
  heartbeatTimeout(): void {
    const error = new Error("Heartbeat timeout");
    this.emit("error", error);
    this.end(error);
  }

  private end(reason?: Error): void {
    if (this.closed) return;
    this.closed = true;
    this.broker.open--;
    this.channel?.end();
    this.emit("close", reason);
  }
}

class StandInChannel extends EventEmitter {
  closed = false;
  consumer: ((message: Delivery | null) => void) | undefined;
  readonly connection: StandInConnection;
  private readonly pending: ((error: Error) => void)[] = [];
  private readonly unconfirmed = new Set<(error: Error | null) => void>();

  constructor(connection: StandInConnection) {
    super();
    this.connection = connection;
  }

  private get broker(): BrokerStandIn { return this.connection.broker; }

  /** The broker closes the channel only: its error, then its close. The connection stays open. */
  closedByBroker(error: Error): void {
    // amqplib raises a channel's error on the connection when nobody listens to the channel.
    if (this.listenerCount("error") > 0) this.emit("error", error); else this.connection.emit("error", error);
    this.end();
  }

  end(): void {
    if (this.closed) return;
    this.closed = true;
    for (const reject of this.pending.splice(0)) reject(new Error("Channel ended, no reply will be forthcoming"));
    for (const callback of this.unconfirmed) callback(new Error("channel closed"));
    this.unconfirmed.clear();
    this.emit("close");
  }

  async step(step: Step, call: string): Promise<void> {
    if (this.closed) throw channelClosed();
    this.broker.calls.push(call);
    const behaviour = this.broker.behaviour(step, this.connection.attempt);
    if (behaviour === "ok") return;
    const answer = new Promise<void>((_, reject) => this.pending.push(reject));
    if (behaviour === "refuse") setImmediate(() => this.closedByBroker(refusal(step)));
    if (behaviour === "close-connection") setImmediate(() => this.connection.closedByBroker());
    return answer;
  }

  assertExchange(name: string, type: string, options: unknown) {
    return this.step(name.endsWith("_error") ? "declare-error-exchange" : "declare-exchange", `assertExchange ${name} ${type} ${JSON.stringify(options)}`);
  }
  assertQueue(name: string, options: unknown) {
    return this.step(name.endsWith("_error") ? "declare-error-queue" : "declare-queue", `assertQueue ${name} ${JSON.stringify(options)}`);
  }
  bindQueue(queue: string, exchange: string, key: string) {
    return this.step(queue.endsWith("_error") ? "bind-error-queue" : "bind-queue", `bindQueue ${queue} ${exchange} "${key}"`);
  }
  async prefetch(count: number) {
    if (this.closed) throw channelClosed();
    this.broker.calls.push(`prefetch ${count}`);
  }
  async consume(queue: string, onMessage: (message: Delivery | null) => void, options: unknown) {
    await this.step("subscribe", `consume ${queue} ${JSON.stringify(options)}`);
    this.consumer = onMessage;
  }

  ack(message: Delivery): void {
    if (this.closed) throw channelClosed();
    this.broker.calls.push(`ack ${message.fields.deliveryTag}`);
    this.broker.acknowledged.push(message.fields.deliveryTag);
  }

  publish(exchange: string, routingKey: string, content: Buffer, options: Record<string, unknown>, callback: (error: Error | null) => void): boolean {
    if (this.closed) throw channelClosed();
    this.broker.calls.push("publish");
    this.broker.published.push({ exchange, routingKey, content, options });
    this.unconfirmed.add(callback);
    const confirm = () => { if (this.unconfirmed.delete(callback)) callback(null); };
    switch (this.broker.copies) {
      case "confirm": setImmediate(confirm); break;
      case "hold": this.broker.heldCopies.push(confirm); break;
      // RabbitMQ returns a mandatory message before it confirms it.
      case "return": setImmediate(() => { if (options.mandatory) this.emit("return", { fields: { replyCode: 312, replyText: "NO_ROUTE" } }); confirm(); }); break;
      case "refuse": setImmediate(() => this.closedByBroker(refusal("publish"))); break;
    }
    return true;
  }
}
