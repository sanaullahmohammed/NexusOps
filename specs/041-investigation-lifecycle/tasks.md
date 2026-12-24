---

description: "Task list for feature 041, investigation lifecycle and old records"
---

# Tasks: Investigation Lifecycle and Old Records

**Input**: Design documents from `/specs/041-investigation-lifecycle/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required (quickstart.md section 2). Within each story, write the tests first and see them fail. Tests in `NexusOps.Tests` run without
a container or credentials and use a clock that the test moves.

D-numbers refer to [research.md](research.md). Copy names, texts and numbers from the contracts exactly.

**Organization**: by user story, after a Foundation phase:

| Plan stream | Where |
|---|---|
| Foundation | Phase 2 (T002 to T004) |
| A. Investigations | US1 (T005 to T011), US4 (T021, T022) |
| B. Actions | US2 (T012 to T017), US3 (T018 to T020) |
| C. Race test | US5 (T023) |
| Integration | Phase 8 (T024 to T028) |
| Live check | Phase 9 (T029 to T031) |
| Docs | US3 (T020), Phase 10 (T032 to T035) |

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an unfinished task)
- **[Story]**: US1 to US5, as in spec.md. Only the five story phases carry it.

## Standing rules for every task

- **Nothing is committed or pushed** without the maintainer's word.
- **Never run `dotnet user-secrets` or `dotnet user-jwts`.** Never read `secrets.json`, a user-secrets directory or `~/.nexusops-drill/`. Only the
  live-check script reads a connection string, from `/proc/<pid>/environ` into a variable that is never shown.
- **No password, token or connection string** in a tracked file, log excerpt or summary.
- **Every Docker test run** gets `--blame-hang-timeout 10m`, and nothing else runs beside it, except in T028. After every AppHost or integration run:
  `git checkout -- frontend/package-lock.json`. Never commit that file, or `.vscode/`.
- **The maintainer's own volumes and the `watchdog-*` containers** are left alone. The live check has its own worktree and volumes.
- **These do not change:** `NexusOps.AppHost/`, `NexusOps.AgentHost/`, `NexusOps.Messaging/`, `NexusOps.ServiceDefaults/`, the three domain services,
  `NexusOps.Evaluation/`, `notification-service/`, `frontend/`, every existing message, every `.csproj` and `appsettings*.json`, `ISSUES.md`. No package is
  added.
- **Existing tests** change only where a task says so, and no assertion is weakened.
- **Never write a clean-up as `Take(n)` followed by `ExecuteUpdate` or `ExecuteDelete`** (D1).

---

## Phase 1: Setup

- [X] T001 Confirm the starting point at `8881212`: a Release build, and 1303 of 1303 offline tests with `_handoff/lanes-common/test-shards.sh`.

---

## Phase 2: Foundational (blocks US1, US2 and US4)

**Purpose**: the base class and the settings that the new checks need.

- [X] T002 Create `NexusOps.WorkflowOrchestrator/Hosting/PeriodicCheck.cs` (D5) and move
  `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionDeadlineSweep.cs` onto it. The base class holds the loop with its first run at the start, the timer,
  `CallBound`, the care for a call that was given up, and the scope that outlives it. A subclass gives the interval, one check, and the log line of a
  failure. The base class names no domain concept. `NexusOps.Tests/WorkflowOrchestrator/OrderActionDeadlineSweepTests.cs` passes **unchanged**.
- [X] T003 Tests of the settings, first: each key of contracts/settings-and-signals.md at both limits, one beyond each, not a number, and all bad keys named
  without a value. The smallest time limit is longer than the agent's 12 s wait. `NexusOps.Tests/WorkflowOrchestrator/OrderActionLifecycleOptionsValidationTests.cs` for the two new keys of `OrderAction`, and the new
  `NexusOps.Tests/WorkflowOrchestrator/OrderInvestigationLifecycleOptionsValidationTests.cs` for the four of `OrderInvestigation`.
- [X] T004 The settings: `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionLifecycleOptions.cs`, and the new
  `NexusOps.WorkflowOrchestrator/OrderInvestigation/OrderInvestigationLifecycleOptions.cs` with `AddOrderInvestigationLifecycle`, validated at startup.
  `AddOrderInvestigationSaga` takes the configuration, as `AddOrderActionSaga` does; pass it on in
  `NexusOps.WorkflowOrchestrator/Messaging/WorkflowOrchestratorBus.cs`.

**Checkpoint**: the offline suite is green, and the orchestrator behaves as before.

---

## Phase 3: User Story 1 - Every investigation ends, and the log says how (Priority: P1) 🎯 MVP

**Goal**: no investigation stays open, and two log lines tell its story.

**Independent test**: a complete investigation, one with a missing source, and one whose report never comes, with a clock that the test moves.

### Tests (write first)

- [X] T005 [P] [US1] `NexusOps.Tests/WorkflowOrchestrator/OrderInvestigationLimitTests.cs`, on MassTransit's in-memory harness:
  - for each of the seven combinations of missing reports: the state, `TimedOut` for each missing source, `CompletedAt`, and no answer sent;
  - one second before the limit nothing changes. The limit counts from the later of `StartedAt` and the orchestrator's start;
  - late reports and a second overdue message change nothing after the end, and nothing fails for an unknown reference;
  - `order_investigation.started` and `.ended` with every value and level of the contract, for complete, degraded, failed, and ended by the limit. A
    missing order appears as `Order`;
  - no line of the whole run holds the customer, a product name or a stock number.
- [X] T006 [P] [US1] `NexusOps.Tests/WorkflowOrchestrator/OrderInvestigationSweepTests.cs`: one message for each overdue investigation, with a life of one minute,
  through the singleton `IBus`; none for an open one within its limit or for an ended one; nothing in the first `TimeLimitSeconds` after the start; a
  failed read and a failed publish are logged with the type only, and the next check works.
- [X] T007 [P] [US1] Bus tests: `NexusOps.Tests/Bus/Snapshots/rabbitmq-rights.txt`, where only the three lines of `[workflow-orchestrator]` may differ, by the one new
  name. Let the coverage and registration tests in `NexusOps.Tests/Bus/` find the new message by themselves; add it by name only where a test holds a list.

### Implementation

- [X] T008 [US1] Create `NexusOps.Contracts/Messages/OrderInvestigationOverdue.cs`, and add its row to `NexusOps.Contracts/Bus/BusDeclaration.cs` (contracts/bus-and-upgrade.md).
- [X] T009 [US1] Create in `NexusOps.WorkflowOrchestrator/OrderInvestigation/`: `OrderInvestigationLimit.cs`, the only place that computes the limit, with the start time read
  once; `OrderInvestigationQueries.cs` with the overdue query, at most 500, oldest first; `OrderInvestigationStore.cs` with `IOrderInvestigationStore` and its EF
  implementation, so that tests can answer without a database; and `OrderInvestigationLog.cs` with the five events of the
  contract that begin with `order_investigation`.
- [X] T010 [US1] `NexusOps.WorkflowOrchestrator/OrderInvestigation/OrderInvestigationSaga.cs`: the event, ignored after the end and discarded without an instance; one
  finalizing method for both ways to end; the injected `TimeProvider`; the two log lines. The answer to the caller stays as it is.
- [X] T011 [US1] Create `NexusOps.WorkflowOrchestrator/OrderInvestigation/OrderInvestigationSweep.cs` on `PeriodicCheck`, and register it in
  `NexusOps.WorkflowOrchestrator/OrderInvestigation/ServiceCollectionExtensions.cs`.

**Checkpoint**: T005 to T007 pass, and `OrderInvestigationSagaTests`, `BoundedReplyTests` and `EvaluationFixtureTests`, which build the saga
themselves, pass with only one more registration.

---

## Phase 4: User Story 2 - Personal data does not stay forever (Priority: P1)

**Goal**: an action that ended more than 30 days ago holds no name, identity or reason.

**Independent test**: one action of each kind, before and after its time.

### Tests (write first)

- [X] T012 [P] [US2] `NexusOps.Tests/WorkflowOrchestrator/RetentionQueriesTests.cs`, the part about actions: the due expression over a list, for every state, every
  outcome, with and without a note, with each combination of missing times, one second before the limit and at it. The expected value comes from
  data-model.md section 1, written out in the test, not from the code.
- [X] T013 [P] [US2] `NexusOps.Tests/WorkflowOrchestrator/CleanupTests.cs`, the part about actions, over a stand-in for the store: portions of 1,000 until fewer are found;
  the sum in one log line; nothing logged if nothing changed; a failure in the third portion logs the sum so far and the failure; a hanging call ends
  after its limit; the first run at the start, then at the interval. Each due expression gets one reading of the clock per run.
- [X] T014 [P] [US2] `NexusOps.Tests/WorkflowOrchestrator/OrderActionSagaTests.cs`: for each of the seven kinds of ended actions, approve and reject give equal answers
  with personal data and without it (SC-004). `NexusOps.Tests/WorkflowOrchestrator/PendingOrderActionsConsumerTests.cs` stays unchanged: a waiting action is never
  cleaned.

### Implementation

- [X] T015 [US2] The two columns in `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSagaState.cs`, with the table of data-model.md in their comments, and the migration
  `AddReconciledAtAndPersonalDataRemovedAt` in `NexusOps.WorkflowOrchestrator/OrderAction/Migrations/`. Make it with a temporary local `dotnet-ef`, outside the repository's
  files, and set `ProductVersion` back to `10.0.11`. The snapshot changes by the two columns only.
- [X] T016 [US2] `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionQueries.cs`: the due expression, with the warning of D1 as a comment.
- [X] T017 [US2] Create `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionRetentionStore.cs` with `IOrderActionRetentionStore` and its EF implementation (leave
  `IOrderActionReader` as it is), and `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionCleanup.cs` on `PeriodicCheck`: read up to 1,000 references, then change the rows with these references
  that are still due, by the same expression. Add its two events to `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSagaLog.cs`, and register it in
  `NexusOps.WorkflowOrchestrator/OrderAction/ServiceCollectionExtensions.cs`.

**Checkpoint**: T012 to T014 pass.

---

## Phase 5: User Story 3 - A reconciled action can be closed (Priority: P2)

**Goal**: the operator notes a reconciliation with one command from README.md.

**Independent test**: an old action that needs reconciliation, before the note, after it, and after its time.

- [X] T018 [US3] Test first, in `NexusOps.Tests/WorkflowOrchestrator/OrderActionExecutionLimitTests.cs`: a late result clears `ReconciledAt`, whether the new outcome is `Executed` or again
  `RequiresReconciliation`. A result that is ignored leaves the note. T012 covers a note that is older than the end.
- [X] T019 [US3] `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs`: `HandleExecutionCompletedAsync` clears the note.
- [X] T020 [US3] `README.md`, "When an action needs reconciliation": query 1 with its new condition, the command as query 3 (contracts/settings-and-signals.md), what
  `UPDATE 1` and `UPDATE 0` mean, and when the personal data goes afterwards. Replace "no way to mark an item resolved inside the system".

**Checkpoint**: T018 passes. T024 tests the command itself.

---

## Phase 6: User Story 4 - Old investigations are deleted (Priority: P2)

**Goal**: an investigation that ended more than 7 days ago is gone.

**Independent test**: investigations on both sides of the limit, and an open one.

- [X] T021 [US4] Tests first: the part about investigations in `NexusOps.Tests/WorkflowOrchestrator/RetentionQueriesTests.cs` (every state, with and without `CompletedAt`, both sides of
  the limit) and in `NexusOps.Tests/WorkflowOrchestrator/CleanupTests.cs` (as T013).
- [X] T022 [US4] The due expression in `NexusOps.WorkflowOrchestrator/OrderInvestigation/OrderInvestigationQueries.cs`; create
  `NexusOps.WorkflowOrchestrator/OrderInvestigation/OrderInvestigationCleanup.cs` on `PeriodicCheck`, as T017 but deleting; register it.

---

## Phase 7: User Story 5 - The approval race test fails only for a reason (Priority: P3)

**Goal**: both sides win on a slow machine as well.

**Independent test**: ten runs in T028.

- [X] T023 [P] [US5] `NexusOps.IntegrationTests/ApprovalLifecycleTests.cs`: 10 approvals with a deadline 15 s after they are sent, 5 sent 3 s after their deadline, 85 as today (D8).
  The 10 must all be approved, and the 5 must all expire; a failure names how late the slowest event went out. Every present assertion stays.

---

## Phase 8: Integration

- [X] T024 Create `NexusOps.IntegrationTests/RecordLifecycleTests.cs`, and set the four environment values of quickstart.md section 1 in
  `NexusOps.IntegrationTests/WorkflowOrchestratorFixture.cs`. Compare whole rows, so that a column added later is covered too:
  - an open investigation without its reports, started an hour ago, ends by the limit;
  - one old and one young row of each kind, and an open one: only the old ones are cleaned, and exactly the eight columns change;
  - investigations on both sides of 7 days;
  - an old action that needs reconciliation stays complete. The command, **read from README.md**, answers one row, then none, and none for an executed
    action. With the note set back 31 days, the row is cleaned;
  - a second connection holds an old row and gives it a new end, while the clean-up arrives. After it commits, the names are still there (D1). The clean-up
    is waiting at that moment, which the test checks in `pg_stat_activity`;
  - no new `access_refused` in the broker's log.
- [X] T025 The offline suite in Release without new warnings, and `--validate-only`. `git diff` on the unchanged paths of the standing rules is empty.
- [X] T026 The integration suite once, alone: 35 and the new cases.
- [X] T027 Undo each rule of quickstart.md section 2 in a temporary copy, one at a time, and note the test that fails: 15 in all, eight of them the columns. The repeated conditions
  of D1 need T024's test. A rule that no test notices gets a test.
- [X] T028 SC-008: in a temporary copy, repeat the race test five times within one run, once on a quiet machine and once beside a program that keeps all processors
  busy. That program starts when the system is ready, not before. 10 of 10 pass. Note the slowest event of each.

---

## Phase 9: Live check (no chat token, no Azure tokens)

- [X] T029 Write the drill in `_handoff/041-drill/`, reusing `_handoff/039-drill/`: the steps of quickstart.md section 3. Each step prints one line with the wanted and the
  seen result. At the end it searches all output for each password, and the orchestrator's log for a name or a reason. Start the AppHost from a new worktree at
  `8881212`, without using AgentHost's chat.
- [X] T030 **Before:** steps 1 to 5 on the old code, and leave one action waiting for step 6.
- [X] T031 **After:** put this branch's code into the same worktree, and run steps 1 to 8 on the same volumes. In step 5, take the command from README.md exactly as it is
  written there. Then remove the drill's volumes, containers and worktree, and no others.

---

## Phase 10: Docs and close-out

- [X] T032 `README.md`: what is kept and for how long, with the settings; the investigation's limit, its log and its deletion; the places that still hold personal data (D9); the
  upgrade note **before** the steps (contracts/bus-and-upgrade.md); the tests. Written before T031, corrected after T031.
- [X] T033 [P] `CLAUDE.md`: an entry in Current Build State, the settings, the reconciliation paragraph ("There is no endpoint and no 'reconciled' state"), the tests' description and
  count. In feature 032's entry, mark the residual risk about QUA-12 as corrected; other records of earlier features stay.
- [X] T034 [P] `specs/041-investigation-lifecycle/summary.md`: before and after for each step, the 15 undone rules, the ten race runs, the results of the suites, and what is not covered. And a
  draft of the register's text in `_handoff/041-register-followup.md`: REL-15, QUA-12 and QUA-15 fixed.
- [X] T035 Final check: the commands of all CI jobs that a pull request runs, `git diff --check`, `/speckit-analyze` on the finished feature, and
  `/speckit-checklist`. Then report to the maintainer, who triggers the commit.

---

## Requirements to tasks

| Requirements | Tasks |
|---|---|
| FR-001 to FR-003 | T005, T006, T009 to T011, T024 |
| FR-004 to FR-006 | T005, T009, T010 |
| FR-007, FR-008 | T005, T010 |
| FR-009 | T021, T022, T024 |
| FR-010, FR-011, FR-013, FR-014 | T012, T013, T015 to T017, T024 |
| FR-012 | T014, T031 |
| FR-015 to FR-017 | T020, T024, T031 |
| FR-018 | T018, T019 |
| FR-019 to FR-021 | T002, T006, T013, T017, T021, T022 |
| FR-022 | T003, T004 |
| FR-023 | T023, T028 |
| FR-024, FR-027 | T020, T032, T033 |
| FR-025, FR-026 | T030, T031 |
| SC-001 to SC-007, SC-009 | T031 |
| SC-004 | T014, T031 |
| SC-008 | T028 |

---

## Dependencies & Execution Order

- **Phase 2:** T002 is independent of T003 and T004.
- **US1** and **US2** need Phase 2 and share no file, so either can come first. **US3** needs US2's column. **US4** needs US1's query file and US2's tests of the
  clean-up. **US5** needs nothing.
- **Phase 8** needs all stories. **Phase 9** needs Phase 8 and T032's first version. T030 needs only T029, so it can run earlier.
- **Phase 10:** T033 and T034 after T031. T035 is last.

One session does the tasks in order. No worker lanes are planned.

## Parallel Example

```text
T001 → T002; T003 → T004
     → US1: T005, T006, T007 [P] → T008 → T009 → T010 → T011
     → US2: T012, T013, T014 [P] → T015 → T016 → T017 → US3: T018 → T019 → T020 → US4: T021 → T022
T023                                          (at any time)
all  → T024 → T025, T026 → T027, T028 → T029 → T032 → T030 → T031 → T033, T034 [P] → T035
```

## Implementation Strategy

**MVP first.** US1 alone closes REL-15's main gap and can be released by itself.

**Then US2 and US3 together.** Without US3, an action that needs reconciliation keeps its personal data forever. **US4 and US5** are small and
independent for the user.

**The risk is in US2,** because it removes data that nobody can bring back. So its rule is tested as an expression over every combination (T012), with a real
database and a held row (T024), and by undoing each part of it (T027).
