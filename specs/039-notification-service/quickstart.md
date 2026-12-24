# Quickstart: Notification Service

## 1. Setup

- Nothing has to be configured. There is no new package, setting or secret.
- **Offline:** `cd notification-service && npm ci && npm run typecheck && npm test`, and `dotnet test NexusOps.deployable.slnf`
  (baseline at `6fa6874`: 1278 of 1278).
- **Integration suite:** `dotnet test NexusOps.IntegrationTests --blame-hang-timeout 10m` (baseline 35 of 35), once, because the
  generated rights change. It gets no new test.
- Restore `frontend/package-lock.json` after every AppHost or integration run.

## 2. Test map

| Requirement | Test | Asserts |
|---|---|---|
| FR-001, FR-004, FR-005 | `test/notification.test.ts` (new) | the captured message; each value missing, blank, or not a text; not UTF-8, not JSON, no `message`; an unknown value; a new outcome; no reason or identifier repeats a text from the message |
| FR-002 to FR-006 | `test/amqpConsumer.test.ts` (new) | the copy has the same bytes and properties, without `expiration` and `user_id`; the original is acknowledged only after the confirmation; returned or refused: not acknowledged; readable ones between 50 unreadable ones |
| FR-011 to FR-015, FR-017, FR-018 | the same file | each row of research.md's table of events, at each step of the setup: the process goes on, one log line, one connection, everything declared again; 20 refusals; the delays, and when they start again; the limit of 30 s |
| FR-009, FR-016 | `test/healthServer.test.ts` (new) | `503` before the subscription and after each loss, `200` while receiving and after a kept message |
| FR-019 | the same runs | no line holds the password or the connection string |
| FR-010 | `Bus/IsolationRightsTests`, `Bus/RabbitMqRightsGeneratorTests`, the rights snapshot (changed) | only this participant gains the `_error` name, and no `_skipped` |
| FR-022 | `Bus/NotificationFixtureTests` (new) | what MassTransit writes equals the captured file |
| FR-022 | `Bus/BusDeclarationCoverageTests` (changed) | the `_error` name in the service equals the generated one |
| FR-024, FR-025 | `Orders/SeedOrderConsistencyTests` (new) | every line against product and inventory; every total |

No test waits in real time (FR-023).

**SC-006:** each fix is undone once, and at least one test must fail: the listeners attached late, `null` ignored, health on connect, no wait
for the confirmation, `mandatory` left out, `expiration` copied, no check of the values, the parser's error logged, the connection not
closed, the delay reset at once, the limit of 30 s removed, a failed `ack` reported as unreadable, the identifiers logged unchecked, the next
connection opened before the old one has ended, `timeout` or `heartbeat` left out. That makes 15.

## 3. Live check (no chat token, no Azure tokens)

The real AppHost in a separate worktree with its own volumes, first at `6fa6874`, then with this branch on the same volumes.

The old service ends in step 4, and Aspire does not start it again. So the order before the change is 1, 2, 3, 5, 4, and then two
notifications are left waiting for step 6. After the change it is 1 to 8. For step 8 the new service is stopped, and a copy of the old one is
started with the same address.

| Step | Before | After |
|---|---|---|
| **1** a refund expires after one minute (research D9) | logged | logged |
| **2** 20 unreadable and 20 readable notifications, mixed | the unreadable ones are lost | all kept and all logged (SC-001) |
| **3** the queue is deleted | healthy, receives nothing | recovers within 10 s (SC-003) |
| **4** the rights are taken away at a start, and given back | the process ends | tries again, then receives within 60 s (SC-004) |
| **5** the broker is restarted, and frozen for 60 s | noted | recovers; at most one connection (SC-005) |
| **6** two notifications wait across the upgrade | – | logged (SC-009) |
| **7** kept messages are returned with the README's commands, one of them still unreadable | – | the good ones are logged, the bad one is kept again once (SC-002) |
| **8** the old service on the new setup | – | works (FR-026) |

The drill prints no password. It reads a connection string only from `/proc/<pid>/environ` into a variable that is not shown.
