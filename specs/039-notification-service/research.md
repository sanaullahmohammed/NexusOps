# Research: Notification Service

**Source.** The code at `6fa6874`, and trials on 2026-12-24 with a temporary `rabbitmq:4.3-management` container (4.3.8), amqplib
2.4.4 and Node 24.12. The unchanged service ran with exactly the rights it has today. The scripts are in
`NexusOps.worktrees/_handoff/039-plan-checks/`. The container is removed.

**How each fact is marked.**
- **[run]**: seen in a trial, with its name.
- **[code]**: read from the code.
- **[design]**: a decision not exercised yet.

## Current state

| Case | What the service does today | |
|---|---|---|
| not JSON | logs `notification.parse-failed` without a reference; the message is gone | **[run]** O1 |
| a renamed field | logs `Simulated email …: undefined` as `info` and acknowledges it | **[run]** O1 |
| its queue is deleted | `/health` still `200` after 8 s, nothing logged, no queue | **[run]** O2 |
| a refused declare | the process ends with `403 ACCESS_REFUSED` | **[run]** O3 |
| the connection is closed by the broker | reconnects at once, with no delay | **[run]** O4 |
| the connection is cut 250 ms after each start | 39 connections in 10 s | **[run]** R2 |

What amqplib reports:

| Case | Reported as | |
|---|---|---|
| the queue is deleted | a `null` delivery. Channel and connection stay usable | **[run]** P1 |
| a refused declare or subscription | the channel's `error` and `close`, then the rejected call. The connection stays open | **[run]** P2, P3 |
| the broker closes the channel | the channel's `error` and `close`. The connection stays open | **[run]** P5 |
| the broker closes the connection | `close` only, with no `error` | **[run]** P4 |
| `ack` or `nack` on a closed channel | both throw `IllegalOperationError: Channel closed` | **[run]** R2 |
| the server accepts and never answers | rejected after the `timeout` option | **[run]** P6 |
| the server accepts and drops | rejected at once | **[run]** P7 |
| a frozen broker, heartbeat 5 s | `error` and `close` after 15 s, three times the heartbeat | **[run]** P8 |
| `close()` on a frozen broker | returns only when the heartbeat ends the connection, after 15 s | **[run]** P9, P10 |

If nobody listens to the channel's `error`, it is raised on the connection, and there it ends the process **[run]** O3.

## D1. The service sets the message aside, not the broker *(FR-002, FR-003, FR-006, FR-026)*

**Decision.** The service publishes the unreadable message to an exchange of its own,
`notification-service.notification-requested_error`, which is bound to a queue of the same name. It acknowledges the original only
after the broker has confirmed the copy. The copy is sent as `mandatory`, so the broker returns it if no queue takes it.

**Evidence [run].** Both ways were tried on a queue that already held a message:

| | Broker rule (dead-letter policy) | The service itself |
|---|---|---|
| existing queue | accepted, message kept (K1) | accepted, message kept (K4) |
| the place for kept messages is missing | **the message is lost without a sign** (K2) | returned with `NO_ROUTE`, the original stays (K5) |
| rights | none | one more name pair (K3, K4) |
| the old service afterwards | works | works, also with the old rights back (K8) |

FR-003 forbids what happened in K2. This differs from the register's proposal, a broker policy. Its reason, that an existing queue
must not be declared with other arguments, still holds: the queue's declaration does not change here.

**Two properties are not copied.**
- `expiration`: with it, a kept message disappeared after 3 seconds **[run]** K7. FR-008 forbids that. Notifications have none today,
  also when the message that triggered them has one **[run]** envelope2.
- `user_id`: RabbitMQ refuses a message whose `user_id` is not the sender's **[design]**, from its documentation.

Everything else is copied, and the body byte for byte. One header is added, `nexusops-reason`, so that a person sees the reason next to the
message.

**Alternatives rejected.**
- *A dead-letter policy:* K2. It would also add policies, queues and bindings to the definitions document, which holds only users and rights.
- *Both:* two mechanisms for one purpose.
- *Publishing directly to the queue:* needs write on the default exchange, which reaches every queue. It is refused today **[run]** K6.

## D2. One more name for the service's rights *(FR-010)*

**Decision.** `RightsGenerator` gives a raw AMQP client the `<endpoint>_error` name with configure, write and read, as a MassTransit
participant has. It does not add `_skipped`, which only MassTransit uses.

**Why.** Binding the queue needs read on the exchange, publishing needs write **[run]** K4. The name follows the other services, so the
operator finds failed messages in the same way everywhere. No other participant's rights change.

## D3. The service's own loop, not amqplib's recovery *(FR-011 to FR-015)*

**Decision.** The present loop is rewritten. One attempt has one connection and one channel, and ends through one function, whatever the
cause. It runs once per attempt: mark as not receiving, log, close the connection, wait until it is closed, wait for the delay, try again.

- Listeners for `error` and `close` are attached as soon as the connection and the channel exist.
- A `null` delivery, a returned copy and a failed `ack` end the attempt too.
- The next attempt starts only after the old connection has ended. So there is never a second one. On a frozen broker this takes up to 30 s
  (P10, D4).
- An attempt that is not receiving after 30 s is ended.
- Delays: 1, 2, 5, 10, then 30 s, as today. They start again only if the service had been receiving for 30 s.

**Why not amqplib's recovery option.** It reconnects after a lost connection only **[code]** `lib/recovery.js`:
- a deleted queue or a closed channel leaves the connection up (P1, P5), so it would do nothing;
- its counter starts again after each connection, so a broker that drops each one gets no growing delay;
- it has no limit for the setup.

## D4. Limits *(FR-014, FR-016)*

- **Connecting:** `timeout: 5000`, amqplib's limit for a silent server (P6). amqplib offers no other way to stop an attempt to connect. If a
  connection still arrives after the limit of 30 s, it is closed and not used.
- **Heartbeat:** 10 s, requested by the service through `heartbeat=10` in the address. The rest of the address is not touched. A frozen broker is noticed within about 30 s. RabbitMQ's own 60 s would mean about
  three minutes.
- **Prefetch:** 100. Without it the broker sends the whole queue at once. It also limits how many messages are delivered twice after a
  broken connection.

No setting is added.

## D5. What counts as readable *(FR-001, FR-004, FR-005)*

**Decision.** A function without a broker, `readNotification(content)`, returns the five values or a reason. The body must be valid UTF-8 and
JSON with an object `message`, whose five values are texts that are not blank. Unknown values are ignored.

**The reason is one of the service's own sentences,** such as `missing or not a text: orderId`. The parser's error is not logged, because it
quotes the text (O1).

**The identifiers are checked before they are logged:** the reference and the message ID only as a UUID, the order only as up to 32 letters,
digits and hyphens. In a message with shifted fields, any of them could hold a person's text. If one does not fit, the log says that it
could not be read.

## D6. The two sides are compared through one file *(FR-020 to FR-023)*

**Decision.** `notification-service/test/fixtures/notification-requested.json` holds one message as MassTransit writes it.
- A .NET test publishes `NotificationRequested` through MassTransit's in-memory bus and compares the result with the file, apart from IDs,
  times, addresses and the host.
- A Node test reads the same file with `readNotification`.

A change on either side alone breaks one of them. The in-memory bus writes the same envelope as the real one **[run]** envelope, envelope2.

**The Node tests** use `node:test`, with no new package. Node 24 runs the TypeScript files directly, and its faked timers drive a retry loop
**[run]** nodetest. The broker is a stand-in that raises exactly the events of the table above.

## D7. Returning a kept message *(FR-007)*

**Decision.** README.md describes RabbitMQ's shovel, run once with the broker's own command line. It moves the messages that are there when it
starts, and then removes itself. The plugin comes with the image and is switched on without a restart.

**Evidence [run]** R1: both messages moved, with their body, message ID and headers. No definition was left. Because it moves only the messages
that were there at the start, one that is still unreadable is kept again and does not go round.

**To look at a message or remove it:** the management page, which the AppHost already provides.

**Alternative rejected.** *A command or an endpoint of our own:* more code and rights for something rare.

## D8. The seed order *(FR-024, FR-025)*

ORD-0011's line becomes "Noise Cancelling Earbuds" at 179.99, and its total 359.98. No test, case or document outside `specs/` depends on the
old values **[code]**. A test compares all lines with both records.

## D9. The live check needs no Azure tokens *(FR-027)*

The real AppHost runs from a separate worktree, so it has its own volumes, first with the old code and then with the new. The drill
requests a refund over the bus with agent-host's own identity, and a window of one minute lets it expire. That gives a real notification
from the orchestrator without a chat. Test messages are published with
workflow-orchestrator's own identity, the only service that may publish them. The admin user is not used. The broker is restarted with
`rabbitmqctl stop_app` and `start_app`, because restarting the container could change its port.
