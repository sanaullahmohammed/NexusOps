# Feature 039 summary: notification service

**Closes** ISSUES.md REL-13 (an unreadable notification is discarded), REL-14 (the service can stop without a sign, or crash), QUA-14 (a
seed order that does not match its product) and QUA-5 for `notification-service` (no tests; `frontend/` stays with ACC-2).
**Branch** `039-notification-service`, on master `6fa6874`. **Date** 2026-12-24.

## What changed

- **Kept, not lost.** The service copies a notification that it cannot read to `notification-service.notification-requested_error`, waits
  for the broker's confirmation, and only then acknowledges the original.
- **Checked before it counts as read.** All five values must be there. A missing one used to be logged as `undefined`, as if all were well.
- **Always recovers, always says so.** One loop handles every failure, at any step of the setup and while receiving. `/health` is `200`
  only while the service receives.
- **Nothing a person wrote is in the log** of an unreadable notification.
- **Tests.** 99 for the service, with Node's own runner and no broker, in CI on every pull request. One captured message ties both sides
  together.
- **Rights.** The generator gives a raw client its `_error` name. No other participant's rights changed.
- **ORD-0011** has two Noise Cancelling Earbuds, 359.98 in total. A test compares all seed orders with products and inventory.

## Live check: the real AppHost, the same volumes before and after

| Step | Before (`6fa6874`) | After |
|---|---|---|
| 1 a refund expires | logged | logged |
| 2 20 unreadable and 20 readable, mixed | 20 of 20 unreadable ones lost. 10 of them, without an outcome, were logged like good ones. Log lines of others quoted their text | 20 kept, 20 logged, no line with their text |
| 3 the queue is deleted | `200` after 15 s, no queue, a new notification lost | `503` at once, receiving again within 3 s |
| 4 refused after login, for 18 s | **the process ended** | 3 attempts, each naming `declare-exchange`; receiving 28 s after the rights came back |
| 4v refused at login (extra) | tried again | the same, 28 s |
| 5 the broker is stopped and started | recovered | recovered |
| 5 frozen for 60 s | `200` the whole time | `503` after 30 s, then recovered; see below. Never more than one connection in 781 samples |
| 6 notifications wait across the upgrade | 3 left waiting | logged at the start |
| 7 the README's commands, 20 unreadable and 5 readable in `_error` | – | 5 logged, 20 kept again once, nothing left of the shovel |
| 8 the old service on the new setup | – | works, and leaves `_error` alone |

**Upgrading in the wrong order** was seen by accident: the new service met a broker without the new right. It stayed `503`, named
`declare-error-exchange`, kept trying, and the waiting notifications stayed in the queue.

**The freeze.** In 3 of 8 freezes with the AppHost, the service stayed away longer than expected: about 6 minutes in the first. The cause is the
local proxy that Aspire puts before the broker: after the thaw it sometimes answers nobody, while the container's own port answers at once. All
services and the test sender were affected. Connected to the container's port, the service received again 26 s after the thaw in 3 of 3 runs.
The proxy exists only on a developer's machine.

The passwords of all six users were searched for in all output: found nowhere. The broker refused only what step 4 took away.

## Success criteria

| Criterion | Result |
|---|---|
| SC-001, SC-002, SC-003, SC-004, SC-009 | met, live |
| SC-005 | met: the process never ended by itself, and it never had more than one connection. Counted at the service. After a thaw, the broker still accepts the attempts that were given up meanwhile, and closes them within milliseconds |
| SC-006 | met: 15 of 15, below |
| SC-007 | met: under one second |
| SC-008 | met by test |

## Each fix undone once

| Undone | Tests that fail (of 99) |
|---|---|
| listeners attached late | 9 |
| `null` ignored | 3 |
| health on connect | 8 |
| no wait for the confirmation | 5 |
| `mandatory` left out | 2 |
| `expiration` copied | 1 |
| values not checked | 34 |
| the parser's error logged | 6 |
| the connection not closed | 23 |
| the delay reset at once | 1 |
| no limit of 30 s | 9 |
| a failed `ack` reported as unreadable | 1 |
| identifiers logged unchecked | 22 |
| not waiting for the old connection | 1 |
| `timeout` left out / `heartbeat` left out | 1 / 3 |

A renamed field in `NotificationRequested.cs` fails `NotificationFixtureTests`.

The first round missed "not waiting for the old connection", because the test moved the clock too early. The same round showed that
`--test-force-exit` loses results and still reports success, so the tests do not use it.

## Tests

| Suite | Before | After |
|---|---|---|
| `npm test` in `notification-service` | none | **99/99** |
| `dotnet test NexusOps.deployable.slnf` | 1278 | **1303/1303** (25 new) |
| `NexusOps.IntegrationTests` | 35 | **35/35** in the second run |

**The first integration run had one failure**, 34 of 35: `HundredApprovalsAtTheirDeadline`. All 100 actions had ended consistently, but the test
also wants at least one approval to win the race, and none did. Two builds ran beside it. Alone, the suite passed. The slowdown is the likely
cause, not a proven one. The feature does not touch that code.

## Limits

- Nobody is told about a kept notification except by the log and the queue. There is no limit in number or time.
- If the acknowledgement is lost with the connection, a notification is kept, or logged, twice.
- The stand-in raises the events seen in trials with one version of the broker and of amqplib. A new version may behave differently.
- Returning needs the user `guest` in the broker, and leaves the shovel plugin enabled until the container is created again.
- If every copy fails, for example because the disk is full, the service starts again and again, and readable notifications wait too.

## Deviations from the plan

- Step 4 was repeated on both versions. At first it took away the login itself, which the old service survives.
- The upgrade needed a second start: copied files had kept their old times, so the build had skipped them.
- The direct connection without Aspire's proxy was added to find the cause of the slow recovery.
- `npm test` also has a limit of 20 s for each test, so that a test that hangs fails.
