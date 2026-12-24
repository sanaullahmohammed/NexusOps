---

description: "Task list for feature 039, notification service"
---

# Tasks: Notification Service

**Input**: Design documents from `/specs/039-notification-service/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required (FR-020 to FR-023, FR-025, SC-006). Within each story, write the tests first and see them fail. Every
test runs offline, without a broker or credentials, and none waits in real time.

D-numbers refer to [research.md](research.md). Copy names, texts and numbers from the contracts exactly.

**Organization**: by user story, after a Foundation phase:

| Plan stream | Where |
|---|---|
| A. Rights and contract | Phase 2 (T002, T003) |
| B. Service | Phase 2 (T004), US1 (T005 to T008), US2 (T009 to T012), US3 (T013) |
| C. Seed data | US4 (T015, T016) |
| Integration | US3 (T014), Phase 7 (T017, T018) |
| Live check | Phase 8 (T019 to T021) |
| Docs | Phase 9 (T022 to T025) |

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an unfinished task)
- **[Story]**: US1 to US4, as in spec.md. Only the four story phases carry it.

## Standing rules for every task

- **Nothing is committed or pushed** without the maintainer's word.
- **Never run `dotnet user-secrets` or `dotnet user-jwts`.** Never read `secrets.json`, a user-secrets directory or
  `~/.nexusops-drill/`. Only the live-check script reads a connection string, from `/proc/<pid>/environ` into a variable that is
  never shown.
- **No password, token or connection string** in a tracked file, log excerpt or summary.
- **Every Docker test run** gets `--blame-hang-timeout 10m`. After every AppHost or integration run:
  `git checkout -- frontend/package-lock.json`. Never commit that file, or `.vscode/`.
- **The maintainer's own volumes and the `watchdog-*` containers** are left alone. The live check has its own worktree and volumes.
- **These do not change:** `NexusOps.AppHost/`, `NexusOps.AgentHost/`, `NexusOps.WorkflowOrchestrator/`, `NexusOps.ServiceDefaults/`,
  `NexusOps.ProductService/`, `NexusOps.InventoryService/`, `NexusOps.Evaluation/`, `NexusOps.IntegrationTests/`, `frontend/`,
  `NexusOps.Contracts/Messages/`, every `.csproj` and `appsettings*.json`, `ISSUES.md`. No package is added.
- **Existing tests** change only where a task says so, and no assertion is weakened.

---

## Phase 1: Setup

- [X] T001 Confirm the starting point at `6fa6874`: `npm ci` and `npm run typecheck` in `notification-service/`, a Release build, and 1278 of
  1278 offline tests with `_handoff/lanes-common/test-shards.sh`.

---

## Phase 2: Foundational (blocks US1 to US3)

**Purpose**: the rights, the captured message and the stand-in that the stories' tests use.

- [X] T002 Rights (D2), tests first:
  - `NexusOps.Tests/Bus/IsolationRightsTests.cs`: a raw client owns its endpoint and `<endpoint>_error`, but no `_skipped` name.
    Correct the comments that say a raw client has no pair, and add its `_skipped` name to the names that are tried;
  - `NexusOps.Tests/Bus/RabbitMqRightsGeneratorTests.cs`: the same for `notification-service`, with an escaped dot, and the updated
    `NexusOps.Tests/Bus/Snapshots/rabbitmq-rights.txt`, where only the three lines of `[notification-service]` may differ;
  - then `NexusOps.Messaging/BusTopology/RightsGenerator.cs`, with its remarks, and the comment on `NotificationQueue` in
    `NexusOps.Contracts/Bus/BusDeclaration.cs`.
- [X] T003 [P] The captured message (D6). `NexusOps.Tests/Bus/NotificationFixtureTests.cs` publishes one `NotificationRequested` with a text that
  holds a non-ASCII character through MassTransit's test harness, takes the body from the receive context, and compares it with
  `notification-service/test/fixtures/notification-requested.json`:
  - the same names at every level, and the same `messageType` and `message`;
  - IDs, times, addresses and `host` are replaced by fixed values on both sides first;
  - a failure prints the new body with those fixed values, so that the file can be renewed from it. Create the file this way, not by
    hand. It must not hold this computer's name.
- [X] T004 [P] `notification-service/package.json`: `"test": "node --test \"test/**/*.test.ts\""`, and a description that no longer says "every
  terminal outcome". `notification-service/tsconfig.json`: `include` also covers `test/`. Create
  `notification-service/test/brokerStandIn.ts`: a stand-in for amqplib's `connect` that
  - offers only the calls the service uses, and records each one in order;
  - raises exactly the events of research.md's second table, on demand and at any step of the setup;
  - confirms, returns (`return` before the confirmation, as RabbitMQ does) or refuses a published copy;
  - throws `Channel closed` from `ack` after a close, and counts the open connections.

**Checkpoint**: the .NET suite is green. The service behaves as before.

---

## Phase 3: User Story 1 - An unreadable notification is kept (Priority: P1) 🎯 MVP

**Goal**: an unreadable notification is in the `_error` queue, unchanged, and the log says which one it was.

**Independent test**: 50 unreadable and 50 readable notifications, mixed, against the stand-in.

### Tests (write first)

- [X] T005 [P] [US1] `notification-service/test/notification.test.ts`: the first row of quickstart.md section 2. The reasons are those of
  data-model.md section 2. One case puts a person's text into the reference, the order and the message ID, and expects it nowhere in the
  result (D5).
- [X] T006 [US1] `notification-service/test/amqpConsumer.test.ts`, the part about keeping: the second row of quickstart.md section 2, and:
  - the order is copy, confirmation, acknowledgement, log line. Without the confirmation nothing is acknowledged;
  - the copy is persistent and mandatory, goes to the `_error` exchange, and has the header `nexusops-reason`;
  - the fields of `notification.kept` are those of contracts/service-behaviour.md, and no line holds the content;
  - a kept message that is delivered again is kept once more, with one `nexusops-reason`.

### Implementation

- [X] T007 [US1] Create `notification-service/src/notification.ts`: `readNotification(content)` and the check of the identifiers (D5).
- [X] T008 [US1] `notification-service/src/amqpConsumer.ts`: a confirm channel, the `_error` pair declared before subscribing, prefetch 100, and
  the four steps of contracts/service-behaviour.md. Name the queue in a constant `ERROR_QUEUE_NAME`, written out in full, and compare it in
  `Notification_names_equal_the_constants_in_notification_service` (`NexusOps.Tests/Bus/BusDeclarationCoverageTests.cs`) with
  `BusDeclaration.NotificationQueue + "_error"`. `connect` becomes a parameter with amqplib's as the default.

**Checkpoint**: T005 and T006 pass. A failure to keep still ends the process, as every broker error does before US2.

---

## Phase 4: User Story 2 - The service recovers, and never stops without a sign (Priority: P1)

**Goal**: whatever the broker does, the process goes on, says so, and receives again.

**Independent test**: each event of research.md's second table, at each step, against the stand-in.

### Tests (write first)

- [X] T009 [US2] `notification-service/test/amqpConsumer.test.ts`, the part about recovery: the third row of quickstart.md section 2, with faked
  timers. In particular:
  - for each of the nine steps: refused, channel closed, connection closed, no answer for 30 s. Each time the process goes on, exactly one
    `connect-failed` line names the step, and the old connection has ended before the next one opens;
  - while receiving: a `null` delivery, each closing, a returned or refused copy, a failed `ack`. One `amqp-consumer.lost` line with the
    right `cause`, and everything is declared again;
  - the delays 1, 2, 5, 10, 30, 30 s. They go on after 29 s of receiving and start again after 30 s;
  - `close()` that returns late: no new connection until then.
  - `connect` gets `timeout: 5000` and an address with `heartbeat=10`, also when the address already has a query. A connection that arrives
    after the limit is closed and not used.
- [X] T010 [P] [US2] `notification-service/test/healthServer.test.ts`: the fourth row of quickstart.md section 2, over a real loopback port.
  Another path still answers `404`.

### Implementation

- [X] T011 [US2] `notification-service/src/amqpConsumer.ts`: the loop of D3 with the limits of D4, and the heartbeat added to the address. One function ends an attempt, and it runs
  once per attempt. Remove the old handlers. The step's name is kept in one variable that each step sets.
- [X] T012 [US2] `notification-service/src/healthServer.ts` and `notification-service/src/index.ts`: health reads `isReceiving()`, which replaces
  `isConnected()`. Correct the comments. The missing setting still ends the process at once.

**Checkpoint**: all tests of the service pass, and `npm run typecheck` is clean.

---

## Phase 5: User Story 3 - The service's behaviour is tested on every pull request (Priority: P2)

**Goal**: CI runs the tests, and they notice when a fix is lost.

**Independent test**: undo each fix, and see a test fail.

- [X] T013 [US3] `.github/workflows/ci.yml`: a step `Test` with `npm test` after `Type check` in the job `notification-service`. Run the job's
  three commands locally on a fresh copy, without a broker. `npm test` takes less than 30 s (SC-007).
- [X] T014 [US3] Undo each of the 15 fixes of quickstart.md section 2 (SC-006) in a temporary copy, one at a time, and note the test that
  fails. Also rename a field in a copy of `NexusOps.Contracts/Messages/NotificationRequested.cs`, and see T003's test fail (FR-022). A fix
  that no test notices gets a test. The result goes into `summary.md`.

**Checkpoint**: 15 of 15, and the renamed field is noticed.

---

## Phase 6: User Story 4 - The seed orders agree with the products (Priority: P3)

**Goal**: ORD-0011 says what its product says.

**Independent test**: every seed line against both records.

- [X] T015 [P] [US4] `NexusOps.Tests/Orders/SeedOrderConsistencyTests.cs`: for each seed order, each line's name and price against
  `ProductStore.Products`, its name against `InventoryStore.Records`, and the total against the sum of the lines. A failure names the order and the
  SKU. It fails for ORD-0011 only.
- [X] T016 [US4] `NexusOps.OrderService/Data/OrderStore.cs`: ORD-0011 as in data-model.md section 5.

---

## Phase 7: Integration

- [X] T017 The offline suite in Release without new warnings, `--validate-only`, `npm run typecheck` and `npm test`.
- [X] T018 The integration suite once (35 of 35), because the generated rights change.

---

## Phase 8: Live check (no chat token, no Azure tokens)

- [X] T019 Write the drill in `_handoff/039-drill/`, reusing from the earlier drills only what needs no chat token: the steps of quickstart.md section 3. Each step prints
  one line with the wanted and the seen result. Messages are published as D9 says.
  For SC-005 it counts the network connections of the service's process twice a second and searches all
  output for each password at the end. Start the AppHost from a new worktree at `6fa6874`, without AgentHost's chat being used.
- [X] T020 **Before:** run steps 1, 2, 3, 5 and 4, in this order, on the old code, and leave two notifications waiting for step 6.
- [X] T021 **After:** put this branch's code into the same worktree, and run steps 1 to 8 on the same volumes. In step 7, type the commands
  from README.md exactly as they are written there (T022 comes first). Then remove the drill's volumes, containers and worktree, and no others.

---

## Phase 9: Docs and close-out

- [X] T022 `README.md`: in "Failed messages", the notification service's `_error` queue, how to look at, return and remove a kept notification
  (D7), what its health means, and the order of upgrade and rollback; the service's description (`:131`); `npm test` in "Testing"; what CI runs.
  Written before T021, corrected after it.
- [X] T023 [P] `CLAUDE.md`: an entry in Current Build State, the rule about raw clients, the CI table, the tests' description and count. Records of
  earlier features stay as they are.
- [X] T024 [P] `specs/039-notification-service/summary.md`: before and after for each step, the 15 undone fixes, the results of the suites,
  and what is not covered. And a draft of the register's text in `_handoff/039-register-followup.md`: REL-13, REL-14, QUA-5 and QUA-14 fixed,
  with QUA-5's `frontend/` part left to ACC-2.
- [X] T025 Final check: the commands of all CI jobs that a pull request runs, `git diff --check`, `/speckit-analyze` on the finished feature,
  and `/speckit-checklist`. Then report to the maintainer, who triggers the commit.

---

## Requirements to tasks

| Requirements | Tasks |
|---|---|
| FR-001, FR-004, FR-005 | T005 to T008 |
| FR-002, FR-003, FR-006, FR-008 | T006, T008, T021 |
| FR-007 | T021, T022 |
| FR-009, FR-016 | T010, T012 |
| FR-010 | T002, T018 |
| FR-011 to FR-015, FR-017, FR-018 | T009, T011, T021 |
| FR-019 | T009, T019 |
| FR-020, FR-023 | T004 to T006, T009, T010 |
| FR-021 | T013 |
| FR-022 | T003, T005, T014 |
| FR-024, FR-025 | T015, T016 |
| FR-026 | T002, T020, T021 |
| FR-027 | T019 to T021, T024 |
| FR-028 | T022, T023 |
| SC-001 to SC-005, SC-009 | T021 |
| SC-006 | T014 |
| SC-007 | T013 |
| SC-008 | T015 |

---

## Dependencies & Execution Order

- **Phase 2:** T002, T003 and T004 are independent.
- **US1** needs T003 and T004. **US2** needs US1, because both change `amqpConsumer.ts`. **US3** needs US1 and US2.
- **US4** needs nothing and can be done at any time.
- **Phase 7** needs all stories. **Phase 8** needs Phase 7 and T022's first version. T020 needs only T019, so it can run earlier.
- **Phase 9:** T023 and T024 after T021. T025 is last.

The feature is small, and its core is one file, so one session does the tasks in order. No worker lanes are planned.

## Parallel Example

```text
T001 → T002, T003, T004 [P] → T005 [P], T006 → T007 → T008 → T009, T010 [P] → T011 → T012 → T013 → T014
T015 → T016                                   (at any time)
all  → T017, T018 → T022 → T019 → T020 → T021 → T023, T024 [P] → T025
```

## Implementation Strategy

**MVP first.** US1 alone stops the loss of unreadable notifications. **But US1 and US2 are released together:** until US2, a failure to keep a
notification ends the process, which is worse than today for that rare case.

**Then in order:** US3 keeps both true, and US4 is independent. The live check shows what no stand-in can: what the real broker does.
