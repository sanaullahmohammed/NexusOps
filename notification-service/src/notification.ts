// Reading one message, with no broker in sight, so that the rules can be tested alone.

/** The five values of NotificationRequested (NexusOps.Contracts/Messages/NotificationRequested.cs) that this service reads. */
export interface Notification {
  correlationId: string;
  orderId: string;
  actionType: string;
  outcome: string;
  message: string;
}

export type ReadResult =
  | { readable: true; notification: Notification }
  | {
      readable: false;
      /** One of this file's own sentences. It never quotes the message, which can hold what a person wrote. */
      reason: string;
      /** The action's reference and order, if they can be read and look like it. */
      correlationId: string | null;
      orderId: string | null;
    };

const FIELDS = ["correlationId", "orderId", "actionType", "outcome", "message"] as const;

/**
 * Reads a message in MassTransit's envelope, which wraps the payload as `message` next to delivery details.
 * It is readable only if all five values are texts that are not blank: a renamed field used to be logged as
 * "undefined" and counted as done. Values this service does not know are ignored.
 */
export function readNotification(content: Uint8Array): ReadResult {
  let text: string;
  try {
    text = new TextDecoder("utf-8", { fatal: true }).decode(content);
  } catch {
    return unreadable("not valid UTF-8");
  }

  let envelope: unknown;
  try {
    envelope = JSON.parse(text);
  } catch {
    // The parser's own error quotes the text, so it goes nowhere.
    return unreadable("not valid JSON");
  }

  const message = isObject(envelope) ? envelope.message : undefined;
  if (!isObject(message)) {
    return unreadable("no message object");
  }

  const missing = FIELDS.filter((field) => {
    const value = message[field];
    return typeof value !== "string" || value.trim() === "";
  });
  if (missing.length > 0) {
    return unreadable(`missing or not a text: ${missing.join(", ")}`, message);
  }

  const { correlationId, orderId, actionType, outcome, message: body } = message as unknown as Notification;
  return { readable: true, notification: { correlationId, orderId, actionType, outcome, message: body } };
}

/** The value if it is a UUID, else null. In a message with shifted fields, any value could hold a person's text. */
export function asUuid(value: unknown): string | null {
  return typeof value === "string" && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value) ? value : null;
}

/** The value if it looks like an order's ID, else null. */
export function asOrderId(value: unknown): string | null {
  return typeof value === "string" && /^[A-Za-z0-9-]{1,32}$/.test(value) ? value : null;
}

function unreadable(reason: string, message: Record<string, unknown> = {}): ReadResult {
  return { readable: false, reason, correlationId: asUuid(message.correlationId), orderId: asOrderId(message.orderId) };
}

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}
