import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { asOrderId, asUuid, readNotification } from "../src/notification.ts";

const captured = readFileSync(new URL("./fixtures/notification-requested.json", import.meta.url));
const FIELDS = ["correlationId", "orderId", "actionType", "outcome", "message"];
const REFERENCE = "11111111-1111-4111-8111-111111111111";

/** The captured message with some of its five values replaced. undefined removes one. */
function withValues(changes: Record<string, unknown>): Buffer {
  const envelope = JSON.parse(captured.toString());
  Object.assign(envelope.message, changes);
  return Buffer.from(JSON.stringify(envelope));
}

test("the message that MassTransit writes is read", () => {
  const result = readNotification(captured);

  assert.ok(result.readable);
  assert.deepEqual(result.notification, {
    correlationId: REFERENCE,
    orderId: "ORD-0004",
    actionType: "Refund",
    outcome: "Executed",
    message: "Refund of 25.00 for ORD-0004 executed — „done“.",
  });
});

test("the service reads every value that the orchestrator sends", () => {
  // A new value on the .NET side must be looked at here, not ignored without anybody noticing.
  assert.deepEqual(Object.keys(JSON.parse(captured.toString()).message), FIELDS);
});

for (const field of FIELDS) {
  for (const [what, value] of [["missing", undefined], ["null", null], ["empty", ""], ["blank", " \n"], ["a number", 7], ["an object", {}]] as const) {
    test(`${field} is ${what}: unreadable, and the reason names it`, () => {
      const result = readNotification(withValues({ [field]: value }));

      assert.ok(!result.readable);
      assert.equal(result.reason, `missing or not a text: ${field}`);
      assert.equal(result.correlationId, field === "correlationId" ? null : REFERENCE);
      assert.equal(result.orderId, field === "orderId" ? null : "ORD-0004");
    });
  }
}

test("several missing values are all named", () => {
  const result = readNotification(withValues({ orderId: undefined, outcome: undefined }));
  assert.ok(!result.readable);
  assert.equal(result.reason, "missing or not a text: orderId, outcome");
});

test("a value the service does not know, and an outcome it does not know, change nothing", () => {
  const result = readNotification(withValues({ currency: "EUR", outcome: "SomethingNew" }));
  assert.ok(result.readable);
  assert.equal(result.notification.outcome, "SomethingNew");
  assert.deepEqual(Object.keys(result.notification), FIELDS);
});

for (const [what, content, reason] of [
  ["not UTF-8", Buffer.from([0x7b, 0xff, 0xfe, 0x7d]), "not valid UTF-8"],
  ["empty", Buffer.alloc(0), "not valid JSON"],
  ["not JSON", Buffer.from("not json"), "not valid JSON"],
  ["cut off", captured.subarray(0, 300), "not valid JSON"],
  ["null", Buffer.from("null"), "no message object"],
  ["a text", Buffer.from('"message"'), "no message object"],
  ["a list", Buffer.from("[]"), "no message object"],
  ["without message", Buffer.from("{}"), "no message object"],
  ["message is a text", Buffer.from('{"message":"x"}'), "no message object"],
  ["message is a list", Buffer.from('{"message":[]}'), "no message object"],
] as const) {
  test(`${what}: ${reason}`, () => {
    assert.deepEqual(readNotification(content), { readable: false, reason, correlationId: null, orderId: null });
  });
}

test("nothing that a person wrote reaches the reason or the identifiers", () => {
  const SECRET = "Customer Jane Roe is ill";
  for (const content of [
    Buffer.from(SECRET),
    Buffer.from(`{"message": ${SECRET}}`),
    Buffer.from(JSON.stringify({ message: SECRET })),
    withValues({ correlationId: SECRET, orderId: SECRET, outcome: undefined }),
    withValues({ [SECRET]: SECRET, message: undefined }),
  ]) {
    const result = readNotification(content);
    assert.ok(!result.readable);
    assert.doesNotMatch(JSON.stringify(result), /Jane|Customer|ill/);
  }
});

test("only what looks like an identifier is taken for one", () => {
  assert.equal(asUuid(REFERENCE), REFERENCE);
  assert.equal(asUuid("B9DF0000-2342-5D32-44A2-08DF6199C112"), "B9DF0000-2342-5D32-44A2-08DF6199C112");
  for (const value of [undefined, null, 7, "", "m-1", `${REFERENCE} Jane`, `Jane\n${REFERENCE}`]) assert.equal(asUuid(value), null);

  assert.equal(asOrderId("ORD-0004"), "ORD-0004");
  assert.equal(asOrderId("A".repeat(32)), "A".repeat(32));
  for (const value of [undefined, null, 7, "", "Jane Roe", "ORD-0004\n", "A".repeat(33)]) assert.equal(asOrderId(value), null);
});
