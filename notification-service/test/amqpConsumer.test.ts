import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test, { mock, type TestContext } from "node:test";
import { startNotificationConsumer } from "../src/amqpConsumer.ts";
import { BrokerStandIn, STEPS, type Behaviour, type CopyBehaviour } from "./brokerStandIn.ts";

const QUEUE = "notification-service.notification-requested";
const ERRORS = `${QUEUE}_error`;
const PASSWORD = "s3cret-passw0rd";
const URL_ = `amqp://notification-service:${PASSWORD}@broker:5672`;
const MESSAGE_ID = "b9df0000-2342-5d32-44a2-08df6199c112";
const REFERENCE = "11111111-1111-4111-8111-111111111111";
const good = readFileSync(new URL("./fixtures/notification-requested.json", import.meta.url), "utf8");

const SETUP = [
  "connect",
  "createConfirmChannel",
  'assertExchange notification-requested fanout {"durable":true}',
  `assertQueue ${QUEUE} {"durable":true}`,
  `bindQueue ${QUEUE} notification-requested ""`,
  `assertExchange ${ERRORS} fanout {"durable":true}`,
  `assertQueue ${ERRORS} {"durable":true}`,
  `bindQueue ${ERRORS} ${ERRORS} ""`,
  "prefetch 100",
  `consume ${QUEUE} {"noAck":false}`,
];

type Line = Record<string, unknown> & { event: string; level: string };

/**
 * A clock that only the test moves. It is never given back: the service's loop has no end, and with real timers
 * it would keep the test process alive after the last test. (--test-force-exit is no way out: it lost results of
 * tests that had run, and still reported success.)
 */
function fakeClock() {
  mock.timers.reset();
  mock.timers.enable({ apis: ["setTimeout", "Date"] });
}

/** The real loop over the stand-in. */
async function start(t: TestContext, prepare: (broker: BrokerStandIn) => void = () => {}, url = URL_) {
  fakeClock();
  const lines: Line[] = [];
  const collect = (line: string) => { assert.ok(!line.includes(PASSWORD), "a log line holds the password"); lines.push(JSON.parse(line)); };
  t.mock.method(console, "log", collect);
  t.mock.method(console, "error", collect);
  const broker = new BrokerStandIn();
  prepare(broker);

  const consumer = startNotificationConsumer(url, broker.connect);
  const settle = async () => { for (let i = 0; i < 30; i++) await new Promise((resolve) => setImmediate(resolve)); };
  await settle();
  return {
    broker, consumer, lines, settle,
    events: (event: string) => lines.filter((l) => l.event === event),
    advance: async (ms: number) => { mock.timers.tick(ms); await settle(); },
  };
}

const failAt = (step: string, behaviour: Behaviour) => (broker: BrokerStandIn) => { broker.behaviour = (s, attempt) => (s === step && attempt === 1 ? behaviour : "ok"); };

// ---- User Story 1: an unreadable notification is kept -------------------------------------------------

test("everything is declared as it was, and the place for unreadable ones before subscribing", async (t) => {
  const s = await start(t);
  assert.deepEqual(s.broker.calls, SETUP);
  assert.deepEqual(s.events("amqp-consumer.started").map(({ timestamp, ...l }) => l), [
    { level: "info", event: "amqp-consumer.started", exchange: "notification-requested", queue: QUEUE, attempt: 0 },
  ]);
});

test("a readable notification is logged as before, and acknowledged", async (t) => {
  const s = await start(t);
  const tag = s.broker.deliver(good);
  const { timestamp, ...line } = s.events("notification.logged")[0]!;
  assert.deepEqual(line, {
    level: "info",
    event: "notification.logged",
    correlationId: REFERENCE,
    orderId: "ORD-0004",
    actionType: "Refund",
    outcome: "Executed",
    simulatedEmail: "Simulated email to ops@nexusops.example: Refund of 25.00 for ORD-0004 executed — „done“.",
  });
  assert.deepEqual(s.broker.acknowledged, [tag]);
  assert.equal(s.broker.published.length, 0);
});

test("an unreadable one is copied unchanged, without a lifetime and a sender's name", async (t) => {
  const s = await start(t);
  const content = Buffer.from([0x00, 0xff, 0x7b, 0x22]);
  s.broker.deliver(content, {
    messageId: MESSAGE_ID, contentType: "application/vnd.masstransit+json", correlationId: "c", deliveryMode: 1,
    expiration: "3000", userId: "workflow-orchestrator", headers: { own: "header" },
  });
  await s.settle();

  assert.equal(s.broker.published.length, 1);
  const { exchange, routingKey, content: copied, options } = s.broker.published[0]!;
  assert.deepEqual([exchange, routingKey], [ERRORS, ""]);
  assert.ok(copied.equals(content));
  assert.deepEqual(options, {
    messageId: MESSAGE_ID, contentType: "application/vnd.masstransit+json", correlationId: "c", deliveryMode: 1,
    headers: { own: "header", "nexusops-reason": "not valid UTF-8" }, persistent: true, mandatory: true,
  });
});

test("the original is acknowledged only after the broker has confirmed the copy, and then logged", async (t) => {
  const s = await start(t, (b) => { b.copies = "hold"; });
  const content = good.replace('"outcome"', '"result"');
  const tag = s.broker.deliver(content, { messageId: MESSAGE_ID });
  await s.settle();
  assert.deepEqual(s.broker.acknowledged, []);
  assert.equal(s.events("notification.kept").length, 0);

  s.broker.heldCopies[0]!();
  assert.deepEqual(s.broker.calls.slice(SETUP.length), ["publish", `ack ${tag}`]);
  const { timestamp, ...line } = s.events("notification.kept")[0]!;
  assert.deepEqual(line, {
    level: "error", event: "notification.kept", reason: "missing or not a text: outcome",
    messageId: MESSAGE_ID, correlationId: REFERENCE, orderId: "ORD-0004", queue: ERRORS,
  });
  assert.equal(s.events("notification.logged").length, 0);
});

test("the log never holds the content, and an identifier that does not look like one is null", async (t) => {
  const s = await start(t);
  const envelope = JSON.parse(good);
  Object.assign(envelope.message, { correlationId: "Jane Roe", orderId: "Jane Roe", outcome: null, message: "Jane Roe is ill" });
  s.broker.deliver(JSON.stringify(envelope), { messageId: "Jane Roe" });
  s.broker.deliver("Jane Roe is ill");
  await s.settle();

  const kept = s.events("notification.kept");
  assert.equal(kept.length, 2);
  for (const line of kept) assert.deepEqual([line.messageId, line.correlationId, line.orderId], [null, null, null]);
  assert.doesNotMatch(JSON.stringify(s.lines), /Jane|ill/);
});

test("50 unreadable and 50 readable ones, mixed: each is handled, and the service stays healthy", async (t) => {
  const s = await start(t);
  const tags = Array.from({ length: 100 }, (_, i) => s.broker.deliver(i % 2 ? good : `broken ${i}`));
  await s.settle();

  assert.equal(s.events("notification.logged").length, 50);
  assert.equal(s.events("notification.kept").length, 50);
  assert.deepEqual(s.broker.published.map((c) => c.content.toString()), Array.from({ length: 50 }, (_, i) => `broken ${i * 2}`));
  assert.deepEqual([...s.broker.acknowledged].sort((a, b) => a - b), tags);
  assert.equal(s.consumer.isReceiving(), true);
  assert.equal(s.broker.attempts, 1);
});

test("a kept one that is returned and still unreadable is kept once more, with one reason", async (t) => {
  const s = await start(t);
  s.broker.deliver("broken", { headers: {} });
  await s.settle();
  s.broker.deliver("broken", s.broker.published[0]!.options as { headers: Record<string, unknown> });
  await s.settle();

  assert.equal(s.broker.published.length, 2);
  assert.deepEqual(s.broker.published[1]!.options.headers, { "nexusops-reason": "not valid JSON" });
});

for (const [copies, detail] of [["return", /NO_ROUTE/], ["refuse", /ACCESS-REFUSED/]] as [CopyBehaviour, RegExp][]) {
  test(`the copy is not taken (${copies}): the original stays in the queue, and the service starts again`, async (t) => {
    const s = await start(t, (b) => { b.copies = copies; });
    s.broker.deliver("broken");
    await s.settle();

    assert.deepEqual(s.broker.acknowledged, []);
    assert.equal(s.events("notification.kept").length, 0);
    assert.equal(s.consumer.isReceiving(), false);
    const lost = s.events("amqp-consumer.lost");
    assert.equal(lost.length, 1);
    assert.match(String(lost[0]!.error), detail);
    if (copies === "return") assert.equal(lost[0]!.cause, "keep-failed");

    await s.advance(1000);
    assert.deepEqual(s.broker.calls.slice(-SETUP.length), SETUP);
    assert.equal(s.consumer.isReceiving(), true);
  });
}

// ---- User Story 2: the service recovers, and never stops without a sign -------------------------------

test("connecting has a limit and a heartbeat, and the address is otherwise unchanged", async (t) => {
  const s = await start(t);
  const { url, options } = s.broker.connectArguments[0]!;
  assert.equal(url, `${URL_}?heartbeat=10`);
  assert.equal(options.timeout, 5000);
  assert.deepEqual(options.clientProperties, { connection_name: "notification-service" });
});

test("the heartbeat is added to an address that has settings already", async (t) => {
  const s = await start(t, () => {}, `${URL_}/%2F?frameMax=8192`);
  assert.equal(s.broker.connectArguments[0]!.url, `${URL_}/%2F?frameMax=8192&heartbeat=10`);
});

for (const step of STEPS) {
  for (const behaviour of ["refuse", "close-connection", "silent"] as const) {
    test(`${step}: ${behaviour}. Unhealthy, one line that names the step, then a new attempt`, async (t) => {
      const s = await start(t, failAt(step, behaviour));
      assert.equal(s.consumer.isReceiving(), false);
      if (behaviour === "silent") {
        await s.advance(29_999);
        assert.equal(s.events("amqp-consumer.connect-failed").length, 0);
        await s.advance(1);
        if (step === "connect") { s.broker.lateConnect!(); await s.settle(); }
      }

      const failed = s.events("amqp-consumer.connect-failed");
      assert.equal(failed.length, 1);
      assert.deepEqual([failed[0]!.step, failed[0]!.retryInMs, failed[0]!.attempt], [step, 1000, 0]);
      assert.ok(String(failed[0]!.error).length > 0);
      assert.equal(s.broker.open, 0, "the old connection has ended");
      assert.equal(s.events("amqp-consumer.started").length, 0);
      assert.equal(s.events("amqp-consumer.lost").length, 0);

      const before = s.broker.calls.length;
      await s.advance(999);
      assert.equal(s.broker.attempts, 1);
      await s.advance(1);
      assert.deepEqual(s.broker.calls.slice(before), SETUP);
      assert.equal(s.consumer.isReceiving(), true);
      assert.equal(s.broker.mostOpen, 1);
      s.broker.deliver(good);
      assert.equal(s.events("notification.logged").length, 1);
    });
  }
}

for (const [what, cause, breakIt] of [
  ["the queue is deleted", "consumer-cancelled", (b) => b.deliver(null)],
  ["the broker closes the channel", "channel-closed", (b) => b.current!.channel!.closedByBroker(new Error("406 (PRECONDITION-FAILED)"))],
  ["the broker closes the connection", "connection-closed", (b) => b.current!.closedByBroker()],
  ["the heartbeat finds nobody", "connection-closed", (b) => b.current!.heartbeatTimeout()],
  ["a confirmation cannot be sent", "acknowledge-failed", (b) => { b.current!.channel!.closed = true; b.deliver(good); }],
  ["a copy cannot be sent", "keep-failed", (b) => { b.current!.channel!.closed = true; b.deliver("broken"); }],
] as [string, string, (broker: BrokerStandIn) => void][]) {
  test(`${what}: one line with the cause, then everything is set up again`, async (t) => {
    const s = await start(t);
    assert.equal(s.consumer.isReceiving(), true);
    breakIt(s.broker);
    await s.settle();

    assert.equal(s.consumer.isReceiving(), false);
    const lost = s.events("amqp-consumer.lost");
    assert.equal(lost.length, 1);
    assert.deepEqual([lost[0]!.level, lost[0]!.cause, lost[0]!.retryInMs], ["warn", cause, 1000]);
    assert.equal(s.events("notification.kept").length, 0, "a broken connection is not an unreadable notification");
    assert.equal(s.broker.open, 0);

    const before = s.broker.calls.length;
    await s.advance(1000);
    assert.deepEqual(s.broker.calls.slice(before), SETUP);
    assert.equal(s.consumer.isReceiving(), true);
    assert.equal(s.broker.mostOpen, 1);
  });
}

test("20 refusals in a row: growing delays, never a second connection, and it receives when the right is there", async (t) => {
  const s = await start(t, (b) => { b.behaviour = (step, attempt) => (step === "declare-queue" && attempt <= 20 ? "refuse" : "ok"); });
  for (let i = 0; i < 20; i++) await s.advance(Number(s.events("amqp-consumer.connect-failed").at(-1)!.retryInMs));

  const failed = s.events("amqp-consumer.connect-failed");
  assert.deepEqual(failed.map((l) => l.retryInMs), [1000, 2000, 5000, 10_000, ...Array(16).fill(30_000)]);
  assert.deepEqual(failed.map((l) => l.attempt), Array.from({ length: 20 }, (_, i) => i));
  assert.equal(s.broker.mostOpen, 1);
  assert.equal(s.consumer.isReceiving(), true);
});

test("a broker that drops each connection soon after the start gets growing delays too", async (t) => {
  const s = await start(t);
  for (const wanted of [1000, 2000, 5000, 10_000, 30_000, 30_000]) {
    await s.advance(29_999);
    s.broker.current!.closedByBroker();
    await s.settle();
    assert.equal(s.events("amqp-consumer.lost").at(-1)!.retryInMs, wanted);
    await s.advance(wanted);
    assert.equal(s.consumer.isReceiving(), true);
  }

  await s.advance(30_000);
  s.broker.current!.closedByBroker();
  await s.settle();
  assert.equal(s.events("amqp-consumer.lost").at(-1)!.retryInMs, 1000, "after 30 s of receiving the delays start again");
});

test("the next connection waits until the old one has ended", async (t) => {
  const s = await start(t, (b) => { b.holdClose = true; });
  s.broker.deliver(null);
  await s.settle();
  await s.advance(60_000);
  assert.equal(s.broker.attempts, 1);

  s.broker.heldCloses[0]!();
  await s.settle();
  await s.advance(1000);
  assert.equal(s.broker.attempts, 2);
  assert.equal(s.broker.mostOpen, 1);
});

test("nothing is handled after the subscription is lost", async (t) => {
  // The broker delivers it again, so handling it here would only log it twice.
  const s = await start(t, (b) => { b.holdClose = true; });
  s.broker.deliver(null);
  s.broker.deliver(good);
  s.broker.deliver("broken");
  await s.settle();
  assert.equal(s.events("notification.logged").length, 0);
  assert.equal(s.broker.published.length, 0);
  assert.equal(s.events("amqp-consumer.lost").length, 1);
});

for (const url of ["http://broker", "not an address", ""]) {
  test(`amqplib itself, with the address "${url}": logged and tried again, the process goes on`, async (t) => {
    const lines: string[] = [];
    fakeClock();
    t.mock.method(console, "log", (line: string) => lines.push(line));
    const consumer = startNotificationConsumer(url);
    for (let i = 0; i < 20; i++) await new Promise((resolve) => setImmediate(resolve));
    mock.timers.tick(1000);
    for (let i = 0; i < 20; i++) await new Promise((resolve) => setImmediate(resolve));
    assert.deepEqual(lines.map((l) => JSON.parse(l)).map((l) => [l.event, l.step, l.retryInMs]), [
      ["amqp-consumer.connect-failed", "connect", 1000],
      ["amqp-consumer.connect-failed", "connect", 2000],
    ]);
    assert.equal(consumer.isReceiving(), false);
  });
}

test("a refusal without a text still says something", async (t) => {
  // Node reports a refused connection to a name with two addresses as an error with a code and no text.
  const connect = () => Promise.reject(Object.assign(new AggregateError([], ""), { code: "ECONNREFUSED" }));
  const lines: string[] = [];
  fakeClock();
  t.mock.method(console, "log", (line: string) => lines.push(line));
  startNotificationConsumer(URL_, connect as never);
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(JSON.parse(lines[0]!).error, "ECONNREFUSED");
});
