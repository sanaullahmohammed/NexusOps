---

description: "Task list for feature 032, approval lifecycle"
---

# Tasks: Approval Lifecycle

**Input**: Design documents from `/specs/032-approval-lifecycle/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. FR-033 and FR-034 demand them, as do SC-001, SC-002, SC-005, SC-006, SC-008 and SC-009.
- Offline tests (`NexusOps.Tests`) need no broker, no database and no credential.
- Real-bus tests (`NexusOps.IntegrationTests`) run on Docker, and in CI only on a push to master.
- Within each story, write the tests first and see them fail. A compile failure counts.
- Tests move a clock (`NexusOps.Tests/ManualTimeProvider.cs`). Only the periodic check's own timer runs in
  real time.

D-numbers refer to [research.md](research.md), and P-numbers to the plan checks it cites. "The state table" is
"Every message in every state" in [contracts/deadlines-and-outcomes.md](contracts/deadlines-and-outcomes.md).
Copy texts, names and numbers from the contracts exactly, because the tests assert them.

**Organization**: by user story, after a Foundation phase. The plan's lanes are cut by file, not by story, so
one lane serves several stories:

| Plan stream | Where |
|---|---|
| Three facts to verify first | Phase 1 (T001) |
| Foundation | Phase 2 (T004 to T023) |
| A. Saga | US1 (T024, T027, T028), US2 (T031 to T035), US4 (T042, T044, T046) |
| B. Check and list | US1 (T025, T029), US3 (T036, T039, T040) |
| C. AgentHost | US1 (T026, T030), US3 (T037, T038, T041), US4 (T043, T045, T047) |
| D. Integration tests | Phase 7 (T049 to T054) |
| Docs | Phase 8 (T056, T060 to T062) |
| Live drill | Phase 1 (the before half: T002), Phase 8 (the after half: T059) |

**Shared files, settled.**
- No file is owned by two lanes at the same time (see the Lanes table). Foundation creates three pieces that a
  lane then takes over: the new constructor in `OrderActionSaga.cs` (lane A), and the still empty
  `OrderActionDeadlineSweep.cs` and `PendingOrderActionsConsumer.cs` (lane B).
- After T021, no lane changes the registration, the log events, the metrics, the columns or the policy. If a
  lane needs such a change, it asks.
- `NexusOps.IntegrationTests/ApprovalLifecycleTests.cs` is one file. T050 writes it, and T051 to T054 extend
  it, in that order.
- These helpers are reused as they are: `FixedTimeProvider`, `ManualTimeProvider`, `TestCallers`,
  `CapturingLoggerProvider` (`NexusOps.Tests/AgentHost/ChatGuardrails/`), and the meter listener of
  `OrderActionSagaTests.cs:637-674`, as a pattern to copy.
- `CapturingLoggerProvider.Named` matches a prefix, so `Named("order_action.sweep")` also finds
  `order_action.sweep_failed`. Add the space: `Named("order_action.sweep ")`.

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an unfinished task)
- **[Story]**: US1 to US4, as in spec.md. Only the four story phases carry it.

## Standing rules for every task

- **Workers never commit, never push, and never write Claude memory.** Each lane delivers a patch and a
  progress file (T003).
- **Never run `dotnet user-secrets` or `dotnet user-jwts`.** Never read `secrets.json`, a user-secrets
  directory, `~/.nexusops-drill/`, a container's environment or `/proc/<pid>/environ`. The one exception is
  the drill's scripts: they load the callers' tokens, and a service's connection string from
  `/proc/<pid>/environ`, into variables that are never echoed. Never print `AZURE_AI_FOUNDRY_API_KEY`.
- **No password, `amqp://` address with credentials, token, caller name or subject** in a tracked file, log
  message, log excerpt, transcript or summary. New logs and metric tags also carry no request reason and no
  rejection reason (FR-029, SC-008).
- **Docker:**
  - only the orchestrator runs the AppHost or `NexusOps.IntegrationTests`, one at a time, and every test run
    gets `--blame-hang-timeout 10m`;
  - T001's containers are named `spike032-*`, use host ports 45000 to 45999, and are removed afterwards;
  - never touch Aspire's `redis-*`, `postgres-*` or `rabbitmq-*` containers or volumes.
- **After every AppHost or integration run:** `git checkout -- frontend/package-lock.json`. Never commit that
  file, or `.vscode/`.
- **Versions stay:** MassTransit 8.5.13 and Aspire 13.6.5. No package is added.
- **These do not change:** `NexusOps.AppHost/AppHost.cs`, both hosts' `Program.cs`, `NexusOps.Messaging/`,
  `NexusOps.ServiceDefaults/`, `notification-service/`, `NexusOps.AgentHost/Tools/`,
  `NexusOps.Contracts/ToolNames.cs`, every `appsettings*.json` and `.csproj`, `.github/`, `ISSUES.md` and
  `ROADMAP.md`.
- **Existing tests** change only where a task says so, and no assertion is weakened.
- **Web searches** are generic, and never name the repository or its owner.
- Workers never touch the main worktree or the `deps-pins` worktree.

---

## Phase 1: Setup

**Purpose**: settle three facts that the design relies on and nobody has seen yet, record the "before" half of
the drill on the untouched system, and prepare the lanes. All three tasks are the orchestrator's.

- [X] T001 Verify three facts, in `/home/sleipnir/projects/NexusOps.worktrees/_handoff/032-verify/`.

  Start from a copy of the spike's scratch, `_handoff/032-spike-scratch/` (its `src/`, `host/`, `defs/` and
  `lib.sh`), and leave the original alone. Use the containers `spike032-rabbit` (`rabbitmq:4.3-management`)
  and `spike032-pg` (`postgres:18.3`).
  1. **The list's route under generated rights** (D13; the prototype did not have it).
     - Add `ListPendingOrderActions`, `PendingOrderActionList` and their row to the scratch contracts, as in
       contracts/bus-and-upgrade.md. Load the broker with the definitions that `NexusOps.Messaging` generates
       from them.
     - One host connects as `workflow-orchestrator`, with a consumer on the endpoint `PendingOrderActions`
       that answers a fixed list, and faults if the request has no caller. It has the orchestrator's retry
       intervals and `PublishFaults = false`. A second host connects as `agent-host` and sends the request,
       with a timeout of 5 s.
     - **Expected:** the answer arrives; a request without a caller comes back as `RequestFaultException`, and
       its message is in `PendingOrderActions_error`; a request sent as `order-service` is refused; the broker
       logs no other `access_refused`.
  2. **The fixture's settings** (for T049).
     - In a scratch project that references `NexusOps.AppHost` and `Aspire.Hosting.Testing` 13.6.5, create the
       builder as `WorkflowOrchestratorFixture.cs:193-202` does. It takes the six bus passwords from
       configuration, so nothing is written to the AppHost's secrets.
     - Add `appHost.CreateResourceBuilder<ProjectResource>("workflow-orchestrator")
       .WithEnvironment("OrderAction__SweepIntervalSeconds", "1")`. Build and start nothing. Evaluate that
       resource's environment as `EnvironmentOf` in `NexusOps.Tests/Bus/AppHostBusWiringTests.cs:32` does,
       which resolves no password, and print only the entries that begin with `OrderAction__`.
     - **Expected:** the setting is there, with the value `1`. T052 then shows that a setting reaches the
       process, because its text names the limit.
  3. **An old orchestrator that receives the new message** (D14, marked as not exercised).
     - Run the prototype orchestrator once, so that `OrderActionOverdue` is bound to `OrderActionSagaState`,
       and stop it. Start the orchestrator built from `git archive c8a253c` on the same broker and database.
       Publish one `OrderActionOverdue` as `workflow-orchestrator`.
     - **Expected:** the message ends in `OrderActionSagaState_skipped`, the endpoint still answers a refund
       request, and the broker refuses nothing.

  Write what each check showed in `verdict.md`, ending `VERIFY-032-DONE`, and remove the containers. If a fact
  is different: the first one stops Foundation until D13 and contracts/bus-and-upgrade.md are corrected, the
  second changes T049, and the third changes the table of mixed versions in contracts/bus-and-upgrade.md,
  "Upgrade". Otherwise mark the last point of D13 and the `[design]` in D14 as run, in research.md.
- [X] T002 Live drill, **before** half: steps S, L, E, R, N and P of quickstart.md §3, in that order (FR-035),
  with the kit in `/home/sleipnir/projects/NexusOps.worktrees/_handoff/032-drill/`.
  - **When.** Before T048, which is the first change to the main worktree's code. Choose the moment so that
    T059 follows within 24 hours, because step U needs an action that is still inside its window.
  - **Where.** In the main worktree, whose code must equal master `c8a253c`: `git diff --stat c8a253c -- .
    ':!specs' ':!CLAUDE.md' ':!.specify'` is empty. Start the AppHost with
    `_handoff/025-drill/apphost.sh before032`, on the developer's own volumes, and keep them. Never read that
    pane as a whole: it prints the dashboard's login token.
  - **Kit.** `lib032.sh` holds quickstart.md §3's helpers and sources `_handoff/030-drill/lib030.sh`.
    `drill-before.sh` logs to `before-drill.log`.
  - **Tokens.** They expire at 2026-12-24 03:33 UTC. If they have expired, ask the user to run this command,
    and wait:

    ```bash
    ! bash /home/sleipnir/projects/NexusOps.worktrees/_handoff/025-drill/mint-tokens.sh
    ```

  - **Record** each step against its "Before" row in `before-notes.md`, and the references of step P's two
    actions in `before-state.env`.
  - **Afterwards.** Stop the AppHost, keep its volumes, restore `frontend/package-lock.json`, and search the
    log and the notes as quickstart.md's "Checks after the drill" says.
- [X] T003 Lane setup in `/home/sleipnir/projects/NexusOps.worktrees/_handoff/032-impl/`. It does not wait
  for a commit of the design files: the lanes read them in the main checkout.
  - Create the folder with `logs/`, `032-lanes.env`, `common-rules.md` (from
    `_handoff/030-impl/common-rules.md`, changed to the standing rules above) and one `brief-<lane>.md` per
    lane. A brief names the lane's tasks, the files it owns (the Lanes table) and its delivery.
  - The scripts in `_handoff/lanes-common/` need `LANES_IMPL` (this folder), `LANES_ENV` (its `032-lanes.env`)
    and `LANES_SPECS` (`/home/sleipnir/projects/NexusOps/specs/032-approval-lifecycle`).
  - Create the worktree `impl-032-foundation` at the branch's HEAD with `git worktree add --detach`, under
    `/home/sleipnir/projects/NexusOps.worktrees/`. Record the base commit and the fingerprint in
    `032-lanes.env`.
  - After T023, create `impl-032-saga`, `impl-032-sweep` and `impl-032-agenthost` at the same commit. In each,
    run `git apply --index` with `foundation.patch`. Foundation is then in the index, so a lane's `git diff`
    holds only the lane's own work.
  - **Delivery of every lane:**
    1. `git add -N` on its new files, then `git diff -- <its files> > _handoff/032-impl/<lane>.patch`;
    2. a check that the patch applies: `git archive <base>` into an empty folder, `foundation.patch` on it,
       then `git apply --check <lane>.patch`;
    3. `_handoff/032-impl/<lane>-progress.md`, with one line per task, the test summary and any deviation,
       ending `LANE-<lane>-032-DONE`.
  - Launch each lane with `launch-lane.sh` in a herdr workspace of its own, with the model and effort from the
    Lanes table, and check its model banner. Close the workspace when the lane is done.

**Checkpoint**: the verdict is written, the lanes can start, and the before half has a time that fits T059.

---

## Phase 2: Foundational (blocks lanes A, B and C)

**Purpose**: everything that more than one lane compiles against. Afterwards the periodic check does nothing
yet, the list consumer refuses, and the saga ignores the new message, so every existing test still passes.
Lane Foundation, in `impl-032-foundation`.

### Contracts and bus

- [X] T004 [P] In `NexusOps.Contracts/Dtos/OrderAction.cs`, append `Expired = 6` to
  `OrderActionDecisionOutcome` (FR-005). Its XML doc: "The approval window closed without a decision (feature
  032, FR-005). Nothing was executed and nothing is pending any more: request the action again. Appended, so
  that no existing number moves on the bus." `OrderActionExecutionOutcome` does not change, because an expired
  action was never executed.
- [X] T005 [P] In `NexusOps.Contracts/Dtos/ReconciliationReasons.cs`, add
  `ExecutionUnconfirmed = "execution_unconfirmed"` ("The execution did not report back within its limit.") and
  put it last in `All`, whose comment becomes "All six reasons." (FR-008).
- [X] T006 [P] Create `NexusOps.Contracts/Dtos/PendingOrderAction.cs` (FR-016; data-model.md §7):
  - `public sealed record PendingOrderAction(Guid ApprovalReference, OrderActionType ActionType, string
    OrderId, decimal? Amount, string? RequestedByName, string? Reason, DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt, string? CannotApprove)`. Its doc says that it is made for one caller, that it is
    never stored, and that the requester's issuer and subject are deliberately not in it (FR-020);
  - `public static class CannotApproveReasons` with `OwnRequest = "own_request"` and
    `RequesterUnknown = "requester_unknown"`.
- [X] T007 [P] Create the message records (D1, D8; contracts/bus-and-upgrade.md):
  - `NexusOps.Contracts/Messages/OrderActionOverdue.cs`: `OrderActionOverdue(Guid CorrelationId)`. The doc
    says that it carries no deadline and no state because the saga checks its own, and that it is safe to
    lose, repeat or delay;
  - `NexusOps.Contracts/Messages/PendingOrderActionMessages.cs`:
    `ListPendingOrderActions(CallerIdentity Caller)`, whose caller comes from the token and nothing else, and
    `PendingOrderActionList(IReadOnlyList<PendingOrderAction> Items, int TotalPending)`, whose doc says that a
    total above the number of items means a cut-off list.
- [X] T008 [P] Doc comments only:
  - `NexusOps.Contracts/Messages/OrderActionDecisionMessages.cs`: a rejection's `Reason` is stored with the
    decision and added to the notification. In `OrderActionDecisionResult`, the outcome is also set for
    `AlreadyDecided` once an execution has finished, and `Expired` has none;
  - `NexusOps.Contracts/Messages/NotificationRequested.cs`: the summary (`:6`) and the list of outcomes
    (`:15`) gain "Expired", which no human decision precedes.
- [X] T009 [P] Extend `NexusOps.Tests/Contracts/OrderActionContractCompatibilityTests.cs` (FR-032), with
  MassTransit's serializer options as the other tests there use them:
  - `Expired` travels as the number 6 inside an `OrderActionDecisionResult` and round-trips, and the six older
    values keep 0 to 5;
  - a `PendingOrderAction` without `amount`, `requestedByName`, `reason` and `cannotApprove` in its JSON reads
    with those four null;
  - `ReconciliationReasons_holds_five_distinct_values` becomes six.
- [X] T010 [P] In `NexusOps.Contracts/Bus/BusDeclaration.cs`, add two rows and one response type (FR-031,
  D13):
  - among the human-authority rows: `ListPendingOrderActions`, published by `agent-host`, `RouteKind.Request`,
    consumed at `Endpoint("PendingOrderActions", BusParticipant.WorkflowOrchestrator)`;
  - among the internal rows: `OrderActionOverdue`, published by `workflow-orchestrator`, `RouteKind.Publish`,
    consumed at `OrchActionSaga`;
  - in `ResponseTypes`: `PendingOrderActionList`.
- [X] T011 [P] In `NexusOps.AgentHost/Messaging/AgentHostBus.cs`, add `public static readonly TimeSpan
  ListTimeout = TimeSpan.FromSeconds(5)` (FR-019) with a doc comment like `RejectTimeout`'s, and register
  `ListPendingOrderActions` as a request client with it, beside the other two.

### Settings, policy and data

- [X] T012 [P] Write `NexusOps.Tests/WorkflowOrchestrator/OrderActionLifecycleOptionsValidationTests.cs`
  (FR-011, FR-028), after `BusRepliesOptionsValidationTests.cs`:
  - the defaults are 1440, 120, 30 and 15, and a host without the section starts with them;
  - each key at both ends of its range is valid. One below and one above stops the host, with exactly
    `OrderAction:<Key> must be between <min> and <max>.`, for example
    `OrderAction:SweepIntervalSeconds must be between 1 and 30.`, so the value is not repeated;
  - four bad keys at once give four failures. A value that is not a whole number stops the host and names the
    key;
  - **the limit is long enough** (FR-011): `MinExecutionTimeoutSeconds` is above
    `AgentHostBus.ApproveTimeout`, and the default is above the longest execution. Compute that from T013's
    names: (the number of retry intervals + 1) × `MaxLegs` × `LegTimeout`, plus the sum of the intervals,
    which is 75.85 s today.
- [X] T013 Create `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionLifecycleOptions.cs` (FR-028, D11),
  after `Messaging/BusRepliesOptions.cs`:
  - `OrderActionLifecycleOptions` with `SectionName = "OrderAction"`, the four settings with the defaults and
    ranges of contracts/settings-and-signals.md, and `Min…`/`Max…` constants;
  - `OrderActionLifecycleOptionsValidator`, which reports every bad key;
  - `AddOrderActionLifecycle(this IServiceCollection services, IConfiguration configuration)`: binds the
    section with `ValidateOnStart`, and registers the validator and `TryAddSingleton(TimeProvider.System)`.
    T016 adds the policy to it.

  Give two existing values a readable name, without changing them:
  - in `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionExecutionConsumer.cs:30`,
    `public static readonly TimeSpan LegTimeout` (5 s), used by `PerLegTimeout`, and
    `public const int MaxLegs = 3`;
  - in `NexusOps.WorkflowOrchestrator/Messaging/WorkflowOrchestratorBus.cs:39`,
    `public static IReadOnlyList<TimeSpan> RetryIntervals` (50, 100, 200 and 500 ms), used by
    `UseMessageRetry`.
- [X] T014 [P] Add the columns, the index and the migration (data-model.md §1; D1, D3, D9):
  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSagaState.cs`: `DateTimeOffset? ApprovalExpiresAt`
    and `string? RejectionReason`, each with a doc comment that says when it is written and when it stays
    null;
  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionDbContext.cs`:
    `b.HasIndex(x => new { x.CurrentState, x.RequestedAt })`, with a comment on why (ended rows are never
    deleted, and the check runs every few seconds: 22 ms without it at 300,000 rows, 0.2 ms with it, P3);
  - the migration, from the worktree's root, with throwaway connection strings in
    `ConnectionStrings__workfloworchestrator` and `ConnectionStrings__rabbitmq` if design time asks for them:

    ```bash
    DOTNET_ROOT=/home/sleipnir/.dotnet ~/.dotnet/tools/dotnet-ef migrations add \
      AddApprovalDeadlineAndRejectionReason --project NexusOps.WorkflowOrchestrator \
      --context OrderActionDbContext --output-dir OrderAction/Migrations
    ```

    `Up` adds `timestamp with time zone NULL`, `text NULL` and the index, and nothing else. Set
    `ProductVersion` back to `10.0.11` in the snapshot and the new Designer file, so that their diff shows
    only this change.
- [X] T015 [P] Write `NexusOps.Tests/WorkflowOrchestrator/OrderActionDeadlinesTests.cs` (FR-001, FR-007,
  FR-008, FR-014; data-model.md §3), with a `ManualTimeProvider`:
  - for each open state: just before its deadline the action is not overdue, and at it and after it, it is;
  - `AwaitingApproval`: a stored deadline counts, and a missing one is `RequestedAt` plus the window. A policy
    with another window moves only the missing one;
  - `Executing`: the later of `DecidedAt` and the start counts, so a decision from an hour before the start
    gets the full limit from the start. Without `DecidedAt`, `RequestedAt` counts;
  - `Completed`, `Rejected`, `Failed` and `Expired` have no deadline, and are never overdue.
- [X] T016 Create `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionDeadlines.cs`, the only place that
  computes a deadline (D2):

  ```csharp
  public sealed class OrderActionDeadlines(IOptions<OrderActionLifecycleOptions> options, TimeProvider clock)
  {
      public DateTimeOffset StartedAt { get; }        // the clock when the orchestrator started
      public TimeSpan ApprovalWindow { get; }
      public TimeSpan ExecutionTimeout { get; }
      public TimeSpan ValidationTimeout { get; }
      public DateTimeOffset? DeadlineOf(OrderActionSagaState action);          // null for an ended action
      public bool IsOverdue(OrderActionSagaState action, DateTimeOffset now);  // now >= deadline
  }
  ```

  `StartedAt` is read once, in the constructor. Register the class in `AddOrderActionLifecycle` with
  `TryAddSingleton`. Take the state names from the saga (`nameof(OrderActionSaga.AwaitingApproval)`), here and
  in T019.
- [X] T017 [P] Create `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionApprovalRule.cs` (FR-020): `public
  static string? WhyNot(OrderActionSagaState action, CallerIdentity caller)`. It answers
  `CannotApproveReasons.RequesterUnknown` if the issuer or the subject of the requester is null, `OwnRequest`
  if `IsSameCaller` says so, and otherwise null. The gate (T028) and the list (T039) both use it.
- [X] T018 [P] Write `NexusOps.Tests/WorkflowOrchestrator/OrderActionQueriesTests.cs` (FR-002, FR-017, FR-018,
  D15):
  - build one row for every state, with request and decision times before, at and after each limit, and with
    and without a stored deadline. Run the queries over that list with `AsQueryable()`: the overdue query
    holds exactly the rows for which `IsOverdue` is true, and the pending query exactly the waiting rows for
    which it is false. Repeat it before and after the start grace has passed;
  - both are ordered by `RequestedAt`, then `CorrelationId`. The first holds at most 500 rows, the page 51;
  - the backlog is the count and the oldest request of the pending rows, and has no row if there are none;
  - each query translates with `ToQueryString()` on an `OrderActionDbContext` that uses Npgsql and a server
    that does not exist (P3);
  - `Database.HasPendingModelChanges()` is false, so the migration matches the model.
- [X] T019 Create the queries and the reader (D1, D8, D15):
  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionQueries.cs`: static functions over
    `IQueryable<OrderActionSagaState>`, each with `(actions, OrderActionDeadlines deadlines, DateTimeOffset
    now)`: `Overdue` (references, ordered, at most `MaxOverdue = 500`), `Pending` (the filter), `PendingPage`
    (ordered, at most `MaxListed + 1`, with `MaxListed = 50`) and `Backlog`. As P3 verified them on PostgreSQL
    (the backlog with an anonymous type):

    ```csharp
    // overdue; armed = now >= deadlines.StartedAt + deadlines.ExecutionTimeout
    (x.CurrentState == validating && x.RequestedAt <= validationCut) ||
    (x.CurrentState == waiting && (x.ApprovalExpiresAt ?? x.RequestedAt.AddMinutes(windowMinutes)) <= now) ||
    (armed && x.CurrentState == executing && (x.DecidedAt ?? x.RequestedAt) <= executionCut)
    // pending
    x.CurrentState == waiting && ((x.ApprovalExpiresAt != null && x.ApprovalExpiresAt > now) ||
                                  (x.ApprovalExpiresAt == null && x.RequestedAt > windowCut))
    // backlog, over the pending rows: no row if there are none
    .GroupBy(_ => 1).Select(g => new PendingBacklog(g.Count(), g.Min(x => x.RequestedAt)))
    ```

  - `public sealed record PendingBacklog(int Count, DateTimeOffset? OldestRequestedAt)`, in the same file;
  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionReader.cs`: `IOrderActionReader` with
    `ReadBacklogAsync`, `ReadOverdueAsync`, `ReadPendingAsync` (the page) and `CountPendingAsync`, each with
    `(DateTimeOffset now, CancellationToken cancellationToken)`. Its one implementation,
    `OrderActionReader(OrderActionDbContext db, OrderActionDeadlines deadlines)`, runs the queries with
    `AsNoTracking()`. An empty backlog reads as `new PendingBacklog(0, null)`.
- [X] T020 Add the signals (FR-025, FR-026, FR-029, D10; contracts/settings-and-signals.md):
  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSagaLog.cs`, six events whose fields are in the
    order of the contract's table:

    | EventId | Method | Event | Level |
    |---|---|---|---|
    | 3201 | `Expired` | `order_action.expired` | Information |
    | 3202 | `ValidationExpired` | `order_action.validation_expired` | Warning |
    | 3203 | `ValidationIgnored` | `order_action.validation_ignored` | Information |
    | 3204 | `OutcomeCorrected` | `order_action.outcome_corrected` | Warning |
    | 3205 | `SweepFailed` | `order_action.sweep_failed` | Warning |
    | 3206 | `Sweep` | `order_action.sweep` | Debug |

  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionMetrics.cs`: the constructor also takes a
    `TimeProvider`, which `AddOrderActionMetrics` registers with `TryAddSingleton`. Add
    `Expired(OrderActionType)` for the counter `nexusops.order_action.expired`, and
    `SetBacklog(PendingBacklog?)` for the gauges `nexusops.order_action.pending` (`long`) and
    `nexusops.order_action.pending.oldest_age` (`double`, seconds). Their callbacks return a sequence of
    measurements: none while the backlog is null, and `0` for an empty queue (P6). The age is computed when
    the metric is collected.
- [X] T021 Register everything, with placeholders for the lanes:
  - `NexusOps.WorkflowOrchestrator/OrderAction/ServiceCollectionExtensions.cs`: `AddOrderActionSaga` gains an
    `IConfiguration configuration` parameter. It also calls `AddOrderActionLifecycle(configuration)`, and
    registers `IOrderActionReader` (scoped), the hosted service `OrderActionDeadlineSweep` and the consumer
    `PendingOrderActionsConsumer`;
  - `NexusOps.WorkflowOrchestrator/Messaging/WorkflowOrchestratorBus.cs:27` passes its configuration;
  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionDeadlineSweep.cs`: a `BackgroundService` that does
    nothing yet. It takes `OrderActionDeadlines` in its constructor, so that `StartedAt` is the moment the
    host starts, not that of the first message;
  - `NexusOps.WorkflowOrchestrator/OrderAction/PendingOrderActionsConsumer.cs`: throws
    `NotImplementedException`. An empty answer here would be a false "nothing is waiting" (FR-019);
  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs`:
    - the constructor also takes `OrderActionDeadlines deadlines, TimeProvider clock`;
    - the six `DateTimeOffset.UtcNow` (`:90`, `:103`, `:237`, `:261`, `:263`, `:284`) read the clock instead,
      once per message;
    - a new event `Overdue` (`OrderActionOverdue`), correlated and discarded like `ExecutionCompleted`
      (`:60-64`), with `DuringAny(Ignore(Overdue))`;
  - `.AddOrderActionLifecycle(new ConfigurationBuilder().Build())` in the three harnesses that build the saga
    by hand: `NexusOps.Tests/WorkflowOrchestrator/OrderActionSagaTests.cs:36`, `OrderActionRepeatTests.cs:61`
    and `BoundedReplyTests.cs:157`. No assertion there changes.
- [X] T022 Update the bus tests under `NexusOps.Tests/Bus/` (FR-031), and nothing else in them:
  - `BusDeclarationCoverageTests.cs`: 25 records become 28; 20 routes and 4 response types become 22 and 5, in
    the assertions and the test's name; `ConsumerClasses` gains `PendingOrderActions` with its consumer;
  - `HumanAuthorityRightsTests.cs`: five types become six in two tests and their names.
    `ListPendingOrderActions` sorts after `InvestigateOrderRootCause`;
  - `OrchestratorFaultPublishingTests.cs`: the callback test also runs for the endpoint `PendingOrderActions`;
  - the snapshot, with `NEXUSOPS_UPDATE_SNAPSHOT=1 dotnet test NexusOps.Tests --filter
    RabbitMqRightsGeneratorTests`. Its diff in `Snapshots/rabbitmq-rights.txt` holds exactly the names of
    contracts/bus-and-upgrade.md, "Rights", for `agent-host` and `workflow-orchestrator`, and nothing for the
    others.
- [X] T023 Foundation checkpoint, delivered to `_handoff/032-impl/foundation.patch`.
  - Run `_handoff/lanes-common/ci-dotnet.sh /home/sleipnir/projects/NexusOps.worktrees/impl-032-foundation
    foundation`. It ends with `first_fail=none`: the 635 existing tests pass, and so do the new ones.
  - Deliver as T003 describes. This patch covers every changed file.

**Checkpoint**: the shared types, the policy and the queries exist and are tested. No behaviour has changed.

---

## Phase 3: User Story 1 - An undecided action expires (Priority: P1) 🎯 MVP

**Goal**: an action that nobody decides ends as `Expired`, with one notification, and a late decision can no
longer execute it.

**Independent Test**: spec.md, Story 1. Request an action, let its window close, and check its record, the
order and the notification. Then approve it, and check the answer and the order again.
- Offline: T024 to T026.
- On the real bus: T050, and T051 with 100 approvals that meet their deadline.
- Live: steps S, E and G of T059.

### Tests (write first)

- [X] T024 [P] [US1] Lane A. Write `NexusOps.Tests/WorkflowOrchestrator/OrderActionExpiryTests.cs`
  (FR-001 to FR-007, FR-026, SC-001), and the harness that lane A's three classes share.
  - **The harness**, `NexusOps.Tests/WorkflowOrchestrator/OrderActionLifecycleHarness.cs`: the saga on the
    in-memory harness, built like `OrderActionSagaTests.cs:31-43`, with settings from a dictionary, a
    `ManualTimeProvider` that starts at `FixedTimeProvider.DefaultNow`, a `CapturingLoggerProvider` and a
    meter listener. Its helpers:
    - request a refund or a cancellation, and leave it in `Validating` or in `AwaitingApproval`;
    - publish an `OrderActionOverdue` and wait until the saga has consumed it, without an exception;
    - approve or reject as a given caller, and return the answer;
    - return the row. The in-memory repository returns the live object, so a test can change a row in place,
      for example into one from before the upgrade;
    - return the notifications, the executions and the measurements of one reference.
  - **The deadline.** When an action starts waiting, `ApprovalExpiresAt` is that moment plus the window.
  - **Not due.** An overdue message one second before the deadline changes nothing.
  - **Due.** At the deadline, for a refund and for a cancellation: state `Expired`; `CompletedAt` is now; the
    deadline is unchanged; no decider, no `DecidedAt`, no outcome and no reason; one notification with the
    contract's exact text; one `order_action.expired` at `Information` with `By` = `sweep`; the counter at 1
    with the right `action_type`; and no execution message.
  - **The gate.** After the deadline and with no overdue message, an approval ends the action in the same way,
    with `By` = `gate`, and so does a rejection. The answer is `Expired`, without an outcome and with the
    contract's exact text. The same holds for an approval by the requester and for an action with no recorded
    requester: `Expired`, not feature 025's refusals. A decision without a decider still faults, and the
    action stays as it was.
  - **Before the deadline** (one second), feature 025's two refusals, an approval and a rejection work as
    today.
  - **Afterwards.** Every later approval and rejection gets the same answer with the same time. The row does
    not change, and there is no second notification, log line or count.
  - **From before the upgrade.** A row without a deadline expires at `RequestedAt` plus the window, also
    without a requester, and then has that deadline stored.
  - **In every ended state,** an overdue message changes nothing and does not fault. The same holds for an
    `OrderActionExecutionCompleted` in `Expired`, which is logged as `order_action.completion_ignored` at
    `Warning`.
  - **No identity.** No `order_action.*` entry and no tag holds a caller's name, subject or issuer, or the
    reason the request gave (SC-008).
- [X] T025 [P] [US1] Lane B. Write `NexusOps.Tests/WorkflowOrchestrator/OrderActionDeadlineSweepTests.cs`
  (FR-002, FR-025, FR-027, D1, D10). Use a fake `IOrderActionReader` whose four answers a test can set, and
  MassTransit's in-memory harness as the bus. A publish can be made to throw or hang with `ConfigurePublish`,
  as `OrderActionRepeatTests.cs:73-82` and `BoundedReplyTests.cs:169-178` do for theirs.
  - **One check:** one `OrderActionOverdue` per reference, in the reader's order, each with a time-to-live of
    one hour; none if nothing is due; `order_action.sweep` at `Debug` with the number, only if something is
    due.
  - **The gauges:** no measurement before the first check; the count and the growing age after it; `0` and `0`
    for an empty queue; still correct if every publish fails; no measurement after a failed backlog read.
  - **A failure** in each of the three steps, once as an exception and once as a call that never returns: the
    check ends, for a hanging call at the bound (make it short for the test); one `order_action.sweep_failed`
    holds the type of the exception and nothing of its message; no exception leaves the check; the next one
    works. A hanging publish ends the check at once, not once per reference.
  - **The scope** (D1, P8). Register the fake reader as scoped and disposable, so a test sees when the check's
    scope is disposed of. After a read that never returned, the check has ended and the scope is still there.
    It goes once that read ends. After every other check, it goes when the check ends.
  - **The service:** with an interval of 1 s, the first check runs at the start and the others follow. In a
    real `IHost`, a reader that throws twice and then works stops neither the host nor the checks. Stopping
    the host ends the service without an error entry.
- [X] T026 [P] [US1] Lane C. Extend `NexusOps.Tests/AgentHost/ApprovalEndpointTests.cs` (FR-005): `Expired`
  joins the theory `OrdinaryOutcomes_Answer200_WithTheBodyUnchanged` (`:58`), an `Expired` answer to `/reject`
  passes through as `200` with its message, and neither logs `approval.refused`. These pass on Foundation
  already, because every other status is passed through. They pin that behaviour.

### Implementation

- [X] T027 [P] [US1] Lane A. In `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs`, add the expiry
  (D3, D4):
  - the state `Expired`;
  - `HandleValidationCompletedAsync` (`:149`) stores `ApprovalExpiresAt`, now plus the window, before the
    action starts waiting (`:189`);
  - `When(Overdue)` in `AwaitingApproval`: if `IsOverdue` is false, nothing happens. Otherwise a private
    `ExpireAsync`, which T028 also uses, does this in order: store `DeadlineOf` in `ApprovalExpiresAt` (which
    keeps one that is already there) and set `CompletedAt`; log and count; answer, if there is a decision to
    answer; publish the notification; move to `Expired`;
  - replace `DuringAny(Ignore(Overdue))` with an `Ignore` for each of the other states. T033 and T035 then
    take `Executing` and `Validating` out;
  - `ExecutionCompleted` in `Expired` is ignored and logged, as it is in `Completed` (`:124`);
  - update the class summary, which names the two dead ends that never publish an execution: an expiry is a
    third.
- [X] T028 [US1] Lane A. In the same file, put the deadline into the gate (FR-003 to FR-005; the five checks
  in contracts/deadlines-and-outcomes.md, "The approval gate"):
  - `HandleApproveAsync` (`:213`) and `HandleRejectAsync` (`:254`) read the clock once. After the check for a
    missing decider and before anything else, an overdue action expires, with `By` = `gate` and the answer
    `Expired`;
  - the two refusals of feature 025 come from `OrderActionApprovalRule.WhyNot`, with their answers and texts
    unchanged;
  - `Approve` and `Reject` in `Expired` get that answer again, from the stored deadline. Write its time as
    `yyyy-MM-dd HH:mm:ss` in UTC, with the invariant culture.
- [X] T029 [P] [US1] Lane B. In `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionDeadlineSweep.cs`, write
  the periodic check (FR-002, FR-027, D1):
  - **Dependencies:** `IServiceScopeFactory`, the singleton `IBus`, the options, `OrderActionDeadlines` (T021
    says why), `OrderActionMetrics`, `TimeProvider` and its logger. Never the scoped `IPublishEndpoint`: it
    goes through the bus outbox, which would keep the message for a `SaveChanges` that never comes;
  - **One check** is a public method that tests can call. In a new scope, and with one reading of the clock:
    1. read the backlog and give it to the metrics, or give them null if the read fails;
    2. read the overdue references;
    3. log their number, if there are any, and publish one message for each, with a time-to-live of one hour;
  - **Every read and every publish gets at most 5 s.** Give it a token that ends then, and also stop waiting
    for it (`WaitAsync`): a refused publish may ignore its token, and a read on a hanging database ends about
    a minute after it (P8). Observe the late fault of a call that was given up, as `BoundedReply.cs:39-51`
    does. The bound is a property that a test can shorten;
  - **A read that was given up keeps the check's scope** (D1, P8). Dispose of the scope when that read ends,
    not when the check does: earlier, disposing of it blocks for about a minute and then throws. In every
    other case the check disposes of its scope when it ends;
  - **A failure ends the check.** It is logged with `exception.GetType().Name` only, and `TimeoutException`
    stands for a call that was given up. Only shutdown leaves the loop, because an exception that escapes a
    hosted service stops the host;
  - **The loop** checks at the start, and then on every tick of a `PeriodicTimer` with the configured
    interval.
- [X] T030 [P] [US1] Lane C. In `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`, add `Expired` to the
  description of `/approve` (`:74`): the approval window closed without a decision, nothing was executed, and
  the action has to be requested again. No code changes, because the switch already passes it through (`:51`).

**Checkpoint**: an undecided action expires, also without the periodic check, and the check finds it (REL-3).

---

## Phase 4: User Story 2 - An action the workflow lost track of ends honestly (Priority: P1)

**Goal**: an execution that never reports back ends as `RequiresReconciliation`, and a validation that never
reports back ends as failed. A real result that still arrives corrects the record once. All of it is lane A's.

**Independent Test**: spec.md, Story 2. Approve an action whose execution message is taken away. After the
limit, check the record, the alert and the notification, and that nothing was executed. Then deliver a real
result, and check that the record takes it once.
- Offline: T031 and T032.
- On the real bus: T052.
- Live: step S of T059, on the action that feature 030's drill left behind.

### Tests (write first)

- [X] T031 [P] [US2] Lane A. Write `NexusOps.Tests/WorkflowOrchestrator/OrderActionExecutionLimitTests.cs`
  (FR-008 to FR-010, FR-012, FR-013, FR-026), on T024's harness. No execution consumer is registered, so an
  approved action stays in `Executing`.
  - **At the limit** (120 s after the approval, and not one second before), for a refund and for a
    cancellation: state `Failed`; outcome `RequiresReconciliation`; reason `execution_unconfirmed`; the
    contract's exact description with `120 s`; `CompletedAt` is now; the decider is unchanged; one
    `order_action.reconciliation_required` at `Error`; its counter at 1 with this reason; one notification.
  - **Nothing else happens:** no second execution message, no answer to the approver, and the stored reply
    address is cleared.
  - **After a start.** An action approved an hour before the orchestrator started ends 120 s after the start.
  - **A result after the limit, but before a check,** counts as usual: `Completed`, with no signal.
  - **A later decision** gets `AlreadyDecided` with the outcome and `This action has already been decided.
    Outcome: RequiresReconciliation. {description}`.
  - **A late result,** for each of the four outcomes: the row takes its outcome, description, reason and prior
    status, and `CompletedAt` moves. `Executed` moves the action to `Completed`, and the others leave it
    `Failed`. One `order_action.outcome_corrected` at `Warning` names both outcomes. A second notification
    carries the real one. A late `RequiresReconciliation` is also logged and counted with its own reason, and
    the other three are not.
  - **A second late result** changes nothing and is logged as `order_action.completion_ignored`. There is no
    third notification.
- [X] T032 [P] [US2] Lane A. Extend `NexusOps.Tests/WorkflowOrchestrator/OrderActionExpiryTests.cs` with the
  validation limit (FR-014, FR-026):
  - 30 s after the request, and not one second before, an action in `Validating` ends as `Failed` with no
    outcome, `CompletedAt` now, one `order_action.validation_expired` at `Warning`, no notification, no answer
    to the requester and no reconciliation signal. A later decision gets `NotFound`;
  - a validation result after the limit, but before a check, counts as usual, and the approval window starts
    then;
  - a late validation result changes nothing in `AwaitingApproval`, `Executing`, `Completed`, `Rejected`,
    `Expired` and `Failed` (with and without an outcome). It does not fault, and it is logged as
    `order_action.validation_ignored` with the name of the state.

### Implementation

- [X] T033 [US2] Lane A. In `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs`, add the execution
  limit (D5): `When(Overdue)` in `Executing`. If the action is overdue, record the outcome, the reason, the
  description and `CompletedAt`, clear `ApprovalResponseAddress`, signal, publish the notification and move to
  `Failed`. Share the signal (`:289-294`) with `HandleExecutionCompletedAsync`. Send no answer, and publish no
  execution.
- [X] T034 [US2] Lane A. In the same file, add the correction (FR-012, D6). Split
  `During(Completed, Failed, When(ExecutionCompleted)…)` (`:124`): in `Failed`, if the reason is
  `execution_unconfirmed`, log `order_action.outcome_corrected` with the recorded and the arriving outcome,
  then record the completion exactly as in `Executing`. Otherwise ignore and log it, as today. The comment
  says why no other marker is needed: the reason is then no longer `execution_unconfirmed`.
- [X] T035 [US2] Lane A. In the same file, add the validation limit and the late results (FR-014, D7):
  - `When(Overdue)` in `Validating`: if the action is overdue, set `CompletedAt`, clear
    `RequestResponseAddress`, log `order_action.validation_expired` and move to `Failed`. No notification;
  - `ValidationCompleted` in the six other states is ignored and logged as `order_action.validation_ignored`;
  - every state now names what it does with `Overdue`, as the state table says.

**Checkpoint**: no action can stay in `Validating` or `Executing` for good (REL-12), and the record takes a
real result once.

---

## Phase 5: User Story 3 - An approver sees what is waiting (Priority: P2)

**Goal**: `GET /api/approvals?status=pending` answers the oldest 50 waiting actions and the total, and marks
those the caller cannot approve. A list that could not be read is an error.

**Independent Test**: spec.md, Story 3. Request actions as two callers, list them as one of them, and check
each item. Then approve one by the reference in the list.
- Offline: T036 to T038.
- On the real bus: T053.
- Live: steps L and F of T059.

### Tests (write first)

- [X] T036 [P] [US3] Lane B. Write `NexusOps.Tests/WorkflowOrchestrator/PendingOrderActionsConsumerTests.cs`
  (FR-016 to FR-020, SC-005). Run the consumer in the in-memory harness with a fake `IOrderActionReader` that
  runs `OrderActionQueries` over a list of rows, so the real filter is tested, and with a
  `ManualTimeProvider`.
  - every field of an item, for a refund, for a cancellation (no amount) and for a row without a stored
    deadline, whose `ExpiresAt` is its request time plus the window; oldest first;
  - `CannotApprove`: `own_request` for the caller's own, also if the display name differs; null for the same
    subject from another issuer; `requester_unknown` without a recorded requester;
  - 0, 50, 51 and 60 waiting give 0, 50, 50 and 50 items and the totals 0, 50, 51 and 60. If the count falls
    to 48 between the two reads, the total is 51. With 50 or fewer there is no second read;
  - an action at or past its deadline, or in any other state, is absent;
  - a request without a caller comes back as `RequestFaultException`, and so does a reader that throws;
  - the answer, serialized as MassTransit sends it, holds no issuer and no subject. Use a requester whose
    subject differs from their display name. No log entry holds a name or a reason.
- [X] T037 [P] [US3] Lane C. Write `NexusOps.Tests/AgentHost/ApprovalListEndpointTests.cs` (FR-015, FR-019,
  SC-005; contracts/approval-endpoints.md).
  - **First,** `NexusOps.Tests/AgentHost/ApprovalTestHost.cs` gains a fake consumer for
    `ListPendingOrderActions`, with a `ListResponder`, a `Lists` property and a `GetAsync(query, credential)`,
    all like the ones for approvals. It also registers the request client: without it, no test that maps the
    approval endpoints starts any more.
  - `200` with the body as the orchestrator sent it: every field of an item, `cannotApprove` null and set, a
    total above the number of items, and an empty list with the total 0. The test host writes enums as
    numbers;
  - `400` with `errors.status` = `The only supported status is 'pending'.` for a missing, empty and repeated
    status, for `Pending` and for `all`, with nothing sent;
  - `401` for every `InvalidCredential` and `403` for a caller with only the chat role, both with an empty
    body as for `/approve`, with nothing sent;
  - `504` when nobody answers and `503` when the consumer faults, each with the contract's title and detail;
  - the caller in the request is the token's, whatever the query says;
  - no log entry holds a name, a subject or a reason.
- [X] T038 [P] [US3] Lane C. Write `NexusOps.Tests/Tools/AgentToolListTests.cs` (FR-015): the `IList<AITool>`
  that `AddToolHandlers` registers, resolved as `CallerContextToolTests.cs:35-55` does it, holds exactly the
  nine names in `NexusOps.Contracts.ToolNames`. It passes already, and pins that the list is not a tool.

### Implementation

- [X] T039 [P] [US3] Lane B. In `NexusOps.WorkflowOrchestrator/OrderAction/PendingOrderActionsConsumer.cs`,
  answer the list (D8):
  - throw `InvalidOperationException` if the message has no caller, as the saga does for a missing decider;
  - read the clock once, then the page. With 50 rows or fewer, their number is the total. Otherwise it is
    `Math.Max(count, 51)`, and the answer holds the first 50;
  - `ExpiresAt` comes from `OrderActionDeadlines.DeadlineOf`, and `CannotApprove` from
    `OrderActionApprovalRule.WhyNot`;
  - answer with `RespondAsync`. Only `agent-host` can send this request, on an endpoint of its own, so an
    address that cannot be answered harms nobody else;
  - log nothing.
- [X] T040 [US3] Lane B checkpoint, delivered to `_handoff/032-impl/sweep.patch`. Run `ci-dotnet.sh` on
  `impl-032-sweep` with the tag `sweep` (`first_fail=none`), and deliver as T003 describes.
- [X] T041 [P] [US3] Lane C. In `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`, map `GET /api/approvals`
  in the existing group, so that the approver policy covers it (FR-015, FR-019):
  - take the caller from `CallerIdentityFactory`, as the other two endpoints do;
  - a `status` that is not exactly `pending` is a `Results.ValidationProblem` on `status`, before anything is
    sent;
  - send with `GetBoundedResponse` and `AgentHostBus.ListTimeout`, and answer `200` with the message as it
    came;
  - `RequestTimeoutException` is a `504`, and `RequestFaultException` a `503`;
  - give it a name, a summary, a description (the order, the cap and the total, `cannotApprove`, and that it
    is for approvers) and its response types;
  - the class summary names three endpoints now, and says that the list is not a tool of the agent.

**Checkpoint**: an approver finds a waiting action without being given its reference (QUA-9).

---

## Phase 6: User Story 4 - A rejection keeps its reason (Priority: P3)

**Goal**: the reason of a rejection is stored word for word beside the decider and added to the notification.
One that is too long is refused.

**Independent Test**: spec.md, Story 4. Reject an action with a reason, and check the record and the
notification.
- Offline: T042 and T043.
- On the real bus: T054.
- Live: step R of T059.

### Tests (write first)

- [X] T042 [P] [US4] Lane A. Write `NexusOps.Tests/WorkflowOrchestrator/OrderActionRejectionReasonTests.cs`
  (FR-021, FR-023, FR-024, SC-006), on T024's harness:
  - a reason is stored word for word, with its line breaks, emoji and outer spaces, and also with 600
    characters: the saga never shortens one. The notification ends with ` Reason: ` and the reason. The
    approver's own answer does not contain it;
  - a missing, empty or blank reason stores null, and the notification ends with `was rejected.`, as today;
  - a reason sent for a decided action, or for one past its deadline, is stored nowhere and appears in no
    notification;
  - no log entry holds the reason.
- [X] T043 [P] [US4] Lane C. Extend `NexusOps.Tests/AgentHost/ApprovalEndpointTests.cs` (FR-022, SC-006): a
  reason of 500 characters reaches the bus unchanged, also with line breaks and emoji. One of 501 gives `400`
  with `errors.reason` = `The reason must be at most 500 characters.`, and one with `%00` gives `400` with
  `The reason must not contain a NUL character.`. In both cases nothing is sent. `/reject` without a reason,
  and with a blank one, answers as today.

### Implementation

- [X] T044 [P] [US4] Lane A. In `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs`, keep the
  reason in `HandleRejectAsync` (D9): store it in `RejectionReason` beside the decider, or null if it is null
  or white space, and add ` Reason: {reason}` to the notification's message. The answer (`:268`) keeps today's
  text.
- [X] T045 [P] [US4] Lane C. In `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`, check the reason of
  `/reject` before anything is sent: at most 500 characters (`reason.Length`), in a named constant, then no
  NUL, each with its `Results.ValidationProblem`. The description says that the reason is stored and added to
  the notification, that it is part of the request's address and is logged with the notification, and that it
  must hold nothing confidential (FR-036). Add the `400` to the response types.
- [X] T046 [US4] Lane A checkpoint, delivered to `_handoff/032-impl/saga.patch`. Run `ci-dotnet.sh` on
  `impl-032-saga` with the tag `saga` (`first_fail=none`), compare the saga with the state table once more,
  cell by cell, and deliver as T003 describes.
- [X] T047 [US4] Lane C checkpoint, delivered to `_handoff/032-impl/agenthost.patch`. Run `ci-dotnet.sh` on
  `impl-032-agenthost` with the tag `agenthost` (`first_fail=none`), and deliver as T003 describes.

**Checkpoint**: the reason is in the record and in the notification (QUA-11). All three lanes have delivered.

---

## Phase 7: Integration and the real bus

**Purpose**: put the lanes together in the main worktree, then prove the four stories on a real broker and a
real database under feature 028's rights (FR-034). Lane D writes the tests, and the orchestrator runs them.

- [X] T048 Integrate, in the main worktree (orchestrator). Needs T001, T002, T040, T046 and T047.
  - Run `_handoff/lanes-common/integrate.sh /home/sleipnir/projects/NexusOps foundation saga sweep agenthost`.
    It applies the patches in that order and runs CI's dotnet job after each. A conflict or a failure goes
    back to its lane, and no test is weakened.
  - Write `_handoff/032-impl/integrated.patch`. Create the worktree `impl-032-it` at the same base, with that
    patch in its index, and launch lane D with its brief.
  - The user may commit the integrated code at this point, with `/conventional-commit`. Lane D then starts
    from that commit.
- [X] T049 Lane D. Prepare `NexusOps.IntegrationTests/` for the new cases:
  - **the settings,** in `WorkflowOrchestratorFixture.cs`, before `BuildAsync` (`:234`): on the resource
    builder for `workflow-orchestrator` that T001 verified, `OrderAction__SweepIntervalSeconds` = `1` and
    `OrderAction__ExecutionTimeoutSeconds` = `30`;
  - **the client:** `ListPendingOrderActions`, with a timeout of 20 s, as `ListClient`;
  - **the row:** `OrderActionRow` also reads `ApprovalExpiresAt` and `RejectionReason`. A helper runs one SQL
    statement with parameters and returns the number of rows, so that a test can assert that it changed
    exactly the rows it meant to;
  - **two helpers of `MutationLegIntegrityTests.cs`,** moved without a change to what they do, so that both
    classes can use them: `ReadBrokerRefusalsAsync` (`:209-246`) into the fixture, and `OrchestratorTestBus`
    (`:52-159`) into a file of its own. No assertion of an existing test changes;
  - **`NotificationTap.cs`** (new): connects as `notification-service` through `RawBusClient`, declares and
    binds that service's own queue exactly as `notification-service/src/amqpConsumer.ts:48-50` does, and
    collects the notifications it receives. A test asks for those of one reference. The queue also holds other
    tests' notifications.
- [X] T050 Lane D. Create `NexusOps.IntegrationTests/ApprovalLifecycleTests.cs`, in the fixture's collection,
  with case 1: an action expires (Story 1; FR-002, FR-005, FR-006, SC-001). Every case of this class also
  checks that the broker logged no new `access_refused` (FR-031, SC-009).
  - alice requests a refund of 10.00 on ORD-0001, which could be refunded and which no other test changes.
    Move its `ApprovalExpiresAt` into the past by SQL, with a time from the test's own clock.
  - Within 30 s the row is `Expired`, with no decider. The tap has one notification for it, `Expired`.
  - bob's approval then answers `Expired`, and names the closing time. The order is unchanged, and there is
    still one notification.
- [X] T051 Lane D, after T050. Case 2 in `ApprovalLifecycleTests.cs`: 100 approvals that meet their deadline
  (Story 1; FR-004, FR-027, SC-002).
  - alice requests 100 refunds on ORD-0009, whose refund is always refused, so nothing changes. One more
    action is approved first, as a warm-up.
  - One SQL statement gives them deadlines that are 20 ms apart and begin a few seconds later. For each
    action, two messages are sent around its own deadline:
    - bob's approval, at an offset between 500 ms before it and 500 ms after it. The 100 offsets are evenly
      spaced, and dealt out in a mixed order from a fixed seed;
    - an `OrderActionOverdue` at the deadline, through `OrchestratorTestBus`. It stands for the check of a
      second orchestrator (FR-027).
  - Wait for each moment in short steps against the clock. In the spike, one long `Task.Delay` came back 750
    ms early on this machine, and all approvals fell on one side.
  - Once every row has ended, wait for three more checks. Then, for every action: the answer is `Approved`
    with `Failed`, the row is `Failed` with bob as decider, and the one notification says `Failed`; or the
    answer is `Expired`, the row is `Expired` without a decider, and the one notification says `Expired`.
  - The test fails if either side has no action, and prints how many each side had.
- [X] T052 Lane D, after T051. Case 3 in `ApprovalLifecycleTests.cs`: an execution with no message left (Story
  2; FR-008 to FR-010, FR-013).
  - alice requests a refund of 10.00 on ORD-0003, which no other test changes. By SQL, set the row to
    `Executing`, approved by bob an hour ago.
  - Within 90 s (the limit of 30 s may start with the orchestrator) the row is `Failed`,
    `RequiresReconciliation`, `execution_unconfirmed`. The tap has one notification, with the exact
    description for `30 s`.
  - A later approval answers `AlreadyDecided` with the outcome. The order is unchanged.
- [X] T053 Lane D, after T052. Case 4 in `ApprovalLifecycleTests.cs`: the list (Story 3; FR-015 to FR-018,
  FR-020, SC-004).
  - Three refunds of 10.00, in this order: alice's on ORD-0008, with a unique reason; bob's on ORD-0009; and
    another of alice's on ORD-0009, whose requester is then cleared by SQL.
  - bob's list holds the three in that order, with `null`, `own_request` and `requester_unknown`, alice's
    display name and reason on the first, a total of at least 3, and an `ExpiresAt` of about 24 hours after
    each request.
  - bob approves the first, by the reference that he finds in the list through its reason. It answers
    `Executed`, and the next list no longer holds it. Then he rejects the other two.
  - ORD-0008 is then refunded. The investigation in `BusRefusalTests.cs:302` only reads it and does not look
    at its status, but its comment (`:304`) says that no other test uses the order: correct it.
- [X] T054 Lane D, after T053. Case 5 in `ApprovalLifecycleTests.cs`: a rejection with a reason (Story 4;
  FR-021, FR-023, SC-006). bob rejects alice's refund on ORD-0009 with a reason that holds a line break, an
  emoji and quotes. The row has it word for word beside the decider, and the one notification ends with it.
  Then deliver the lane: the offline job passes, the integration project compiles, and
  `_handoff/032-impl/it.patch` is written as T003 describes.
- [X] T055 Run the whole suite, in the main worktree (orchestrator): apply `it.patch`, then
  `_handoff/lanes-common/ci-dotnet.sh /home/sleipnir/projects/NexusOps it --it`.
  - The 30 existing integration tests and the 5 new ones pass. A failure goes back to the lane that owns the
    code.
  - Run the suite a second time, because case 2 is a race. Record both of its splits.
  - Restore `frontend/package-lock.json`.

**Checkpoint**: every story is proven offline and on a real broker, and the broker refused nothing.

---

## Phase 8: Polish & verification

- [X] T056 [P] Docs. Update `README.md` (FR-036; plan.md, "The Docs stream"):
  - the four sentences that say a notification always follows a decision (`:14`, `:131`, `:318`, `:399`): the
    notification of an expiry does not, and it is the only one;
  - "Caller authentication" (`:243`): three approval endpoints, with the list under the approver role;
  - "OrderActionSaga": seven states in the sentence and the diagram (`:374`), what ends the wait for a
    decision (`:390`) with the answer `Expired`, the list with an example, and the rejection reason with its
    limit and the warning that it is logged and part of the address;
  - "When an action needs reconciliation" (`:401-432`): the sixth reason with its row, the correction that can
    still follow it, and the warning not to move a message back after a fix by hand; query 2 with three
    minutes and what a row in it means now; the last row of the table, which says that nothing expires it. All
    texts are in contracts/settings-and-signals.md;
  - a table of the `OrderAction` settings, the new metrics, and what a growing queue means;
  - "Upgrading to this version": a paragraph for this feature with the order, the first start that expires old
    actions and how to keep them, and the rollback (contracts/bus-and-upgrade.md);
  - "Testing": what the new offline and real-bus tests cover.
- [X] T057 [P] Security review of the diff (orchestrator), recorded in `_handoff/032-impl/sweep.md`. Check
  `git diff c8a253c -- . ':!specs'` and `git status`:
  - no password, `amqp://` address with credentials, token or content of a secrets file;
  - no new log message, metric tag or test output with a requester, a decider, a subject, a request reason or
    a rejection reason. The display name leaves the orchestrator only in `PendingOrderAction` (FR-020, FR-029,
    SC-008);
  - the files that must not change (standing rules) have not changed, so continuous integration needs no new
    secret (SC-009);
  - one new migration, with two nullable columns and one index;
  - the rights snapshot changes only by the names in contracts/bus-and-upgrade.md, and `BusDeclaration.cs`
    gives each new type one publisher (FR-031);
  - no placeholder of T021 is left: no `NotImplementedException`, no empty service, no `DuringAny(Ignore(…))`.
- [X] T058 Full verification, in the main worktree with nothing else running (orchestrator): `ci-dotnet.sh`
  with the tag `final` and `--it`, `npm run typecheck` in `notification-service/`, and
  `frontend/package-lock.json` restored. Record the counts in `_handoff/032-impl/final-notes.md`, against the
  baselines of 635 offline and 30 integration tests (FR-030, SC-009). Then go through the lists of FR-033 and
  FR-034 point by point, and note the test that covers each one.
- [X] T059 Live drill, **after** half, on the integrated code and T002's volumes: steps S, E, G, L, R, U, N
  and F of quickstart.md §3, in that order (FR-035, SC-001, SC-003, SC-004, SC-006, SC-007), with
  `_handoff/032-drill/drill-after.sh`.
  - Step S is about the first start of the new version, so nothing may start the new orchestrator on these
    volumes before it. The tokens are T002's, or new ones from the user.
  - If more than 24 hours have passed since step P, its second action has expired. For step U, request another
    one and set its `ApprovalExpiresAt` to null by SQL, which is what an action from before the upgrade looks
    like. Say so in the notes.
  - Ask the user to read on the dashboard, under Metrics, `workflow-orchestrator`: the two gauges during step
    L, and both counters after step S.
  - Step O is optional and needs the user, who starts the orchestrator from the dashboard. Offer it.
  - Record each step against its "After" row in `after-notes.md`. Then the checks after the drill: `refusals`
    is 0, no credential, token or name in the logs and notes, every process runs again, the response files are
    deleted, and `frontend/package-lock.json` is restored (SC-008, SC-009).
- [X] T060 [P] Docs, after T059. Update `CLAUDE.md` (FR-036):
  - the architecture sentence (`:22`): an undecided action expires, and the list exists;
  - "Current Build State": an entry for feature 032, first under Implemented and in the shape of feature
    030's: what changed, the live verification before and after, the findings that were not obvious, the
    residual risk (research D12 and D17), and the test counts;
  - "Configuration": the four `OrderAction` settings, and the reconciliation bullets with the sixth reason,
    the new query 2 and the sentence at `:331` about an execution that never completes;
  - feature 030's residual risk on that execution gains a **Correction** note in the established form, and so
    does its ISSUES.md REL-12 mention;
  - tension 5's list of domain-bound code, and the bullets on `NexusOps.Tests` and `NexusOps.IntegrationTests`
    with the new tests and counts.
- [X] T061 [P] Docs, after T059. Write `specs/032-approval-lifecycle/summary.md`: the before and after table
  of the drill, the test counts, T001's verdict, case 2's splits, every deviation from the plan with its
  reason, and the residual risk.
- [X] T062 [P] Docs. Draft `_handoff/032-register-followup.md` for the branch after the merge. ISSUES.md does
  not change here (D17):
  - REL-3, REL-12, QUA-9 and QUA-11 → `fixed-in-#NN`, each with a fix note;
  - what stays open: a lost execution is reported and not repaired (REL-1), and one notification can be lost
    after a crash with a long outage (D12);
  - QUA-7 gains this feature's domain-bound additions.
- [X] T063 Final review of the branch and of `specs/032-approval-lifecycle/` (orchestrator):
  - every task above is checked off, and there is no `TODO` or debugging leftover;
  - T057's search for credentials and identities runs once more, over the documents written since;
  - the plan's Constitution Check still holds, version 2.1.0 of the constitution is in the diff, and
    `CLAUDE.md` names 032 as the active plan;
  - quickstart.md's test map matches the test classes, and the contracts match the code;
  - `/speckit-analyze` runs again on the finished feature, and `/speckit-checklist` after it, because the
    constitution's workflow ends with both. The user chooses the checklist's focus;
  - every `impl-032-*` worktree and herdr workspace that the orchestrator created is closed, and `.vscode/`
    and `frontend/package-lock.json` are not staged.

---

## Dependencies & Execution Order

### Phase dependencies

- **Phase 1:** T001 and T003 start at once. T002 can run at any time before T048.
- **Phase 2:** T004 to T008 first, in parallel, then T009 to T011, in parallel. T012, T013 and T014 need none
  of them. T016 needs T013, T014 and its tests in T015. T017 needs T006. T019 needs T016 and its tests in
  T018, and T020 needs T019. T021 needs all of these, T022 needs T021, and T023 is last. If T001's first fact
  turns out differently, T010 and T011 are corrected.
- **Phases 3 to 6** (the lanes) start from T023's patch. Inside a lane the order is:
  - A: T024, T027, T028, T031, T032, T033, T034, T035, T042, T044, T046;
  - B: T025, T029, T036, T039, T040;
  - C: T026, T030, T037, T038, T041, T043, T045, T047.
- **Phase 7:** T048 needs T001, T002, T040, T046 and T047. T049 to T054 follow one another. T055 needs T054.
- **Phase 8:** T056 and T057 follow T055. T058 follows both, and T059 follows T058. T060 and T061 follow T059.
  T062 can run any time after T055. T063 is last.

### Story dependencies

- **US1** is the MVP. It needs only Foundation.
- **US2** shares the saga and the periodic check with US1. The check needs no change for it, because the
  overdue query already covers all three states.
- **US3** needs only Foundation: the list shows what waits, whether or not anything expires.
- **US4** shares files with US1 (`HandleRejectAsync`) and US3 (`ApprovalEndpoints.cs`), so it comes after them
  in the same lanes. Its behaviour depends on neither.

### Lanes (herdr, one worktree each; workers never commit or write memory)

| Lane | Worktree | Model, effort | Tasks | Files owned |
|---|---|---|---|---|
| Orchestrator | main | this session | T001 to T003, T048, T055, T057 to T059, T063 | none: runs the scratch checks, the AppHost, the drill and the Docker tests, and applies the patches |
| Foundation | `impl-032-foundation` | claude-sonnet-5-5, medium | T004 to T023 | `NexusOps.Contracts/**`; `NexusOps.WorkflowOrchestrator/OrderAction/**` and `Messaging/WorkflowOrchestratorBus.cs`; `NexusOps.AgentHost/Messaging/AgentHostBus.cs`; in `NexusOps.Tests/`: `Contracts/**`, `Bus/**`, `WorkflowOrchestrator/OrderAction{LifecycleOptionsValidation,Deadlines,Queries}Tests.cs`, and one line each in the three harnesses of T021 |
| A: saga | `impl-032-saga` | claude-sonnet-5-5, high | T024, T027, T028, T031 to T035, T042, T044, T046 | `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs`; in `NexusOps.Tests/WorkflowOrchestrator/`: `OrderActionLifecycleHarness.cs`, `OrderAction{Expiry,ExecutionLimit,RejectionReason}Tests.cs` |
| B: sweep | `impl-032-sweep` | claude-sonnet-5-5, high | T025, T029, T036, T039, T040 | `NexusOps.WorkflowOrchestrator/OrderAction/{OrderActionDeadlineSweep,PendingOrderActionsConsumer}.cs`; in `NexusOps.Tests/WorkflowOrchestrator/`: `OrderActionDeadlineSweepTests.cs`, `PendingOrderActionsConsumerTests.cs` |
| C: agenthost | `impl-032-agenthost` | claude-sonnet-5-5, medium | T026, T030, T037, T038, T041, T043, T045, T047 | `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`; in `NexusOps.Tests/`: `AgentHost/{ApprovalTestHost,ApprovalEndpointTests,ApprovalListEndpointTests}.cs`, `Tools/AgentToolListTests.cs` |
| D: it | `impl-032-it`, from T048 | claude-sonnet-5-5, high | T049 to T054 | `NexusOps.IntegrationTests/**` |
| Docs | main, after T055 | claude-sonnet-5-5, medium, or the orchestrator | T056, T060 to T062 | `README.md`, `CLAUDE.md`, `specs/032-approval-lifecycle/summary.md`, the register draft |

- Lanes A, B and C start from Foundation's patch and touch no common file.
- One Docker-heavy job runs at a time: T001's containers, T002, T055, T058 and T059.
- The main worktree's code stays at master `c8a253c` until T002 is done. T048 is the first change to it.

---

## Parallel Example

```text
# At once:
Orchestrator:   T001, T003 → (at a time that fits T059, before T048) T002
Foundation:     T004 to T008 [P] → T009 to T011 [P] → T012 [P], T014 [P] → T013 → T015 [P] → T016
                → T017 [P], T018 [P] → T019 → T020 → T021 → T022 → T023
# From T023's patch:
Lane A:         T024 → T027 → T028 → T031 → T032 → T033 → T034 → T035 → T042 → T044 → T046
Lane B:         T025 → T029 → T036 → T039 → T040
Lane C:         T026 → T030 → T037, T038 → T041 → T043 → T045 → T047
# Then:
Orchestrator:   T048 → lane D: T049 → T050 → T051 → T052 → T053 → T054 → orchestrator: T055
Docs and rest:  T056 [P], T057 [P], T062 [P] → T058 → T059 → T060 [P], T061 [P] → T063
```

Within one story, these can run at the same time:

| Story | In parallel |
|---|---|
| US1 | T024, T025 and T026 (the tests of three lanes), then T027 with T029 and T030 |
| US2 | T031 and T032. The code is one file, so T033 to T035 follow one another. The whole story runs beside US3, which other lanes do |
| US3 | T036, T037 and T038, then T039 with T041 |
| US4 | T042 and T043, then T044 with T045 |

---

## Implementation Strategy

### MVP first (US1)

Phases 1 and 2, then US1's tasks in the three lanes, integrated by T048 and proven by T050 and T051. An
undecided request then ends by itself, and an old one can no longer move money. That closes REL-3, and could
be merged alone if the rest slipped, if each lane then delivers its patch after US1 instead of at its own
checkpoint, because T048 needs all three lanes: the list consumer refuses instead of answering an empty list, and
AgentHost has no list endpoint yet.

### Incremental delivery

1. **US1:** an undecided action expires, and the gate enforces it (REL-3).
2. **US2:** a lost execution or validation ends honestly, and a real result corrects the record (REL-12).
3. **US3:** approvers see what is waiting (QUA-9).
4. **US4:** a rejection keeps its reason (QUA-11).
5. **Polish:** the docs, the sweep, the full verification, the after drill, the summary and the register
   draft.

## Notes

- **Timeouts as symptoms.** A real-bus test that times out usually means a missing right (028's D7). Read the
  broker's log for `access_refused` before changing any timeout.
- **The race test is allowed to be uneven, not one-sided.** If one side is empty, widen the offsets. Never
  lower the number of approvals or drop the check.
- **The register.** ISSUES.md is edited only on the branch after the merge. T062 drafts it.
- **Commits.** The user commits, with `/conventional-commit`: this file and the other design files now, and
  the code at T048 or at the end. No commit carries a closing keyword, because the four register entries have
  no GitHub issue.
