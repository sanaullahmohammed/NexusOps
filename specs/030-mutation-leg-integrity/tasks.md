---

description: "Task list for feature 030, mutation-leg integrity"
---

# Tasks: Mutation-Leg Integrity

**Input**: Design documents from `/specs/030-mutation-leg-integrity/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. FR-018 and FR-019 demand them, as do SC-001 to SC-005 and SC-009.
- Offline tests (`NexusOps.Tests`) need no broker and no credential.
- Real-bus tests (`NexusOps.IntegrationTests`) run on Docker, and in CI only on a push to master.
- Within each story, write the tests first and expect them to fail (a compile failure counts).
- Each leg-timeout case costs 5 s, because the per-leg bound is hardcoded (QUA-3). Do not shorten it
  for tests.

D-numbers refer to [research.md](research.md), and E-numbers to the spike evidence it cites. "The
reversal table" is the one in [contracts/leg-idempotency.md](contracts/leg-idempotency.md), and "the
outcome table" is [data-model.md](data-model.md) §4.

**Organization**: by user story, after a small Foundation phase of contract additions. The plan's
lanes are cut by file, not by story, so one lane serves several stories:

| Plan stream | Where |
|---|---|
| F0. Verify the poisons | Phase 1 (T001) |
| Foundation | Phase 2 (T005–T011) |
| A. Order ledger | US1 (T012, T015–T017), US3 (T031–T033), US4 (T034, T035) |
| B. Restock | US1 (T013, T018, T019) |
| C. Outcomes and saga | US1 (T014, T020), US2 (T021–T030) |
| D. Failed messages | US5 (T036–T041) |
| E. Integration tests | Phase 8 (T043–T047) |
| Docs | Phase 9 (T049, T050, T054, T055) |
| Live drill | Phase 1 (the before half: T002, T003), Phase 9 (the after half: T053) |

**Shared files, settled.**
- No file is owned by two lanes (see the Lanes table).
- `NexusOps.Tests/WorkflowOrchestrator/OrderActionSagaTests.cs` is lane C's. T014 extends it first,
  then T022.
- `NexusOps.IntegrationTests/MutationLegIntegrityTests.cs` is one file. T044 writes it, and T045,
  T046 and T047 extend it, in that order.
- No task changes `NexusOps.WorkflowOrchestrator/Program.cs`. The meter is registered from
  `AddOrderActionSaga` (T024). A scratch compile at tasks time confirmed that MassTransit 8.5.12's
  `IBusRegistrationConfigurator` converts to `IServiceCollection`.
- Shared test helpers are reused and never edited:
  - `CapturingLoggerProvider` (`NexusOps.Tests/AgentHost/ChatGuardrails/`);
  - the `MeterListener` pattern of `AgentHost/ChatGuardrails/GuardrailObservabilityTests.cs`;
  - the `DispatchProxy` fakes of `Bus/BoundedRequestTests.cs`.

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: US1–US5, as in spec.md

## Standing rules for every task

- **Workers never commit, never push, and never write Claude memory.** Each lane delivers a patch
  and a progress file (T004).
- **Never run `dotnet user-secrets` or `dotnet user-jwts`.** Never read:
  - `secrets.json` or any user-secrets directory, where the AppHost keeps the bus passwords;
  - `~/.nexusops-drill/`;
  - a container's environment, or `/proc/<pid>/environ`.

  The one exception is the Live lane's drill scripts. They read a service's connection string from
  `/proc/<pid>/environ` into an unechoed variable. Never print `AZURE_AI_FOUNDRY_API_KEY`.
- **No password, `amqp://` URI with credentials, bearer token, caller name or subject** in any
  tracked file, log message, log excerpt, transcript or summary. New logs and metrics carry
  references, order ids, action types, reasons and outcomes only (SC-008).
- **Docker:**
  - only the Live lane runs the AppHost or `NexusOps.IntegrationTests`, never two at once, and
    every test run gets `--blame-hang-timeout 10m`;
  - F0's scratch containers are named `spike030-*` and use host ports 45000–45999. They are removed
    afterwards;
  - never touch Aspire's `redis-*`, `postgres-*` or `rabbitmq-*` containers or volumes.
- **Afterwards:** after any AppHost or integration run, restore `frontend/package-lock.json` with
  `git checkout -- frontend/package-lock.json`. Never commit it, or `.vscode/`.
- **Versions:** MassTransit stays at `8.5.12`, and Aspire at `13.6.5`. No package is added:
  `DispatchProxy`, `MeterListener` and `Barrier` are in the base library.
- **Log messages** are source-generated (`[LoggerMessage]`). Each message begins with its event
  name, so that `CapturingLoggerProvider.Named` finds it, and uses an EventId from 3001–3099.
- **Web searches** are generic, and never name the repository or its owner.
- Workers never touch the main worktree or the `floor-026` worktree.

---

## Phase 1: Setup

**Purpose**: settle F0's unknown, record the "before" half of the drill on the untouched system, and
prepare the lanes.

- [X] T001 F0: verify the poisons. Lane F0 is `spike030` (claude-opus-5-5, high, herdr `w11`).
  - **Where.** Work in `/home/sleipnir/projects/NexusOps.worktrees/_handoff/030-f0/`. Leave the
    `spike-030` worktree unchanged: its fingerprint is in `_handoff/030-lanes/030-lanes.env`.
  - **Broker.** A scratch broker, `spike030-f0-rabbit` (`rabbitmq:4.3-management`, a host port in
    45000–45999). Load it with the definitions `NexusOps.Messaging` generates from the worktree's
    declaration. Add the read grant of contracts/failed-messages.md to the JSON by hand: each
    endpoint owner may also read its own `<endpoint>_error` and `<endpoint>_skipped`. The scratch
    passwords never appear in the verdict.
  - **Host.** A scratch host, connected as `workflow-orchestrator`, with:
    - the real `OrderActionSaga` (in-memory saga repository), `OrderActionValidationConsumer` and
      `OrderActionExecutionConsumer`;
    - the orchestrator's retry policy (`UseMessageRetry(r => r.Intervals(50, 100, 200, 500))`);
    - `PublishFaults = false` on every endpoint;
    - responders for the domain legs, each under its own scratch identity.

  Answer each question below with transcripts, in `_handoff/030-f0/verdict.md`:
  1. For each candidate injection, after its retries: is the message in `<endpoint>_error`, with
     nothing in `<endpoint>_skipped` and no `access_refused` in the broker log? The candidates:
     - (a) an `OrderActionExecutionCompleted` for an action in `AwaitingApproval`, published as
       `workflow-orchestrator`;
     - (b) an `ApproveOrderAction` with no decider, sent as a request as `agent-host`;
     - (c) an undeserialisable `BeginOrderActionExecution` (`"correlationId":"not-a-guid"`),
       published as `workflow-orchestrator`. Does MassTransit publish a `ReceiveFault` for it, and
       does `PublishFaults = false` suppress that?
  2. For (b): does the caller get its fault (`RequestFaultException`) within 5 s? Is the action still
     `AwaitingApproval` afterwards, and can it still be decided?
  3. While each poison is retried and set aside, does an approval of another pending action, through
     the same endpoints, execute exactly once?
  4. Under 028's rights as they are (no read grant, and `PublishFaults` at its default), what does
     each injection do? This is the drill's "Before" column.
  5. Which injection should T046 (a published message), T047 (a request) and the drill's step D4
     use? Give each one's exact envelope (headers, `messageType` and body), for `amqp-probe poison`
     and for the tests.
  6. A domain-service endpoint (`/speckit-analyze` finding C1). Send an undeserialisable
     `ExecuteOrderMutation` to order-service's endpoint, as `workflow-orchestrator`. Run order-service
     on its own scratch identity, with its bus as today (`ConfigureEndpoints`, `PublishFaults` at its
     default) and the read grant added. Is the message set aside in its endpoint's `_error` queue with
     no `access_refused`, or does a refused `ReceiveFault` publish make it loop? If it loops, does
     `PublishFaults = false` on that endpoint fix it?

  Remove the `spike030-*` containers and volumes, and confirm the worktree's fingerprint. The
  verdict's last line is `F0-030-DONE`.
- [X] T002 Live drill, **before** half, steps D3, N, D1 and D2 of quickstart.md §3 (FR-020).
  - **Where.** In the main worktree. Its code must be identical to master `418c036`:
    `git diff --stat 418c036 -- . ':!specs' ':!CLAUDE.md' ':!.specify'` is empty. Run the developer's real AppHost
    through `_handoff/025-drill/apphost.sh before030`, and keep its data volumes for T003 and T053.
    Never read the AppHost's pane wholesale: it prints the dashboard's login token.
  - **Kit.** Create `/home/sleipnir/projects/NexusOps.worktrees/_handoff/030-drill/`:
    - `lib030.sh`: quickstart.md §3's helpers, sourcing `_handoff/028-drill/lib028.sh`;
    - `amqp-probe/`: a copy of `_handoff/028-drill/amqp-probe/`, with the `compensate-reply` command
      added. `poison` waits for T003;
    - `drill-before.sh`, which logs to `_handoff/030-drill/before-drill.log`.
  - **Tokens.** alice's and bob's tokens expire at 2026-12-11T07:19Z. If they have expired, ask the
    user to run `_handoff/025-drill/mint-tokens.sh`, and wait.
  - **Confirm on this run** the two points the drill marks unverified:
    - `compensate-reply` receives its reply;
    - Aspire 13.6.5's dashboard offers Start for an exited project (D1, step 6). If it does not,
      restart the AppHost on the same volumes, and record that.
  - **Record** each step's captures in `_handoff/030-drill/before-notes.md`.
  - **Afterwards.** If T001 has finished, leave the AppHost running for T003. Otherwise stop it,
    keeping its volumes, and restore `frontend/package-lock.json`.
- [X] T003 Live drill, **before** half, step D4, and the pending action for step U (FR-020). Needs
  T001.
  - Add `poison` to `_handoff/030-drill/amqp-probe/`. It sends the envelope T001 chose for D4.
  - Run D4's "Before" column on the same volumes as T002. Record:
    - the approval's code and time;
    - the queue depths;
    - the `access_refused` lines: their count, and the first three.
  - Purge the poison with `docker exec "$(rabbit)" rabbitmqctl purge_queue <the queue T001 names>`,
    and record that you did.
  - Leave one refund pending for step U: alice's "Refund 20.00 on order ORD-0007", not approved.
    Record its reference in `_handoff/030-drill/before-state.env`.
  - Stop the AppHost, keeping its volumes. Restore `frontend/package-lock.json`.
  - Run quickstart.md §3's checks (SC-008) on the before log and the notes.
- [X] T004 Lane setup (orchestrator).
  - In `_handoff/030-lanes/ci-dotnet.sh`, point the log directory (`L=…/_handoff/028-impl`) at
    `…/_handoff/030-impl`, and create that directory.
  - Once the user has committed this file, create detached worktrees at the feature branch's HEAD,
    under `/home/sleipnir/projects/NexusOps.worktrees/`:
    - `impl-030-foundation`;
    - `impl-030-order`;
    - `impl-030-inventory`;
    - `impl-030-saga`;
    - `impl-030-faults`.

    Record the base commit and each fingerprint (`_handoff/030-lanes/fingerprint.sh`) in
    `_handoff/030-lanes/030-lanes.env`.
  - Write one brief per lane, `_handoff/030-impl/brief-<lane>.md`. Each brief gives:
    - its task IDs from this file;
    - the files it owns (the Lanes table);
    - the standing rules above;
    - its delivery: run `git add -N` on its new files, then write the `git diff` of its owned paths
      to `_handoff/030-impl/<lane>.patch`; keep a progress file,
      `_handoff/030-impl/<lane>-progress.md`, whose last line is `LANE-<lane>-030-DONE`.
  - Launch each lane in its own herdr tab, with the model and effort from the Lanes table. Check
    each pane's model banner.
  - Lanes B (inventory) and D (faults) start now. Lanes A (order) and C (saga) start from T011's
    patch.

**Checkpoint**: F0 has a verdict, the before log and notes exist, and every lane has a worktree and a
brief.

---

## Phase 2: Foundational (blocks lanes A and C)

**Purpose**: the additive contract changes that later tasks compile against (data-model.md §5).
Lane Foundation, in `impl-030-foundation`.

- [X] T005 [P] In `NexusOps.Contracts/Dtos/OrderAction.cs` (FR-009):
  - give `OrderActionExecutionOutcome` explicit values: `Executed = 0`, `Failed = 1` and
    `FailedAndCompensated = 2`;
  - append `RequiresReconciliation = 3`. Its XML doc says: "A change was made, or may have been
    made, and the workflow could not confirm that it was completed or reverted. Appended, so that no
    existing number moves on the bus.";
  - update the enum's summary to describe all four values (contracts/outcomes-and-signal.md,
    Outcome values).
- [X] T006 [P] Create `NexusOps.Contracts/Dtos/ReconciliationReasons.cs`: `public static class
  ReconciliationReasons`, in namespace `NexusOps.Contracts.Dtos`.
  - It holds five `const string`s:
    - `OrderUnconfirmed = "order_unconfirmed"`;
    - `RestockUnconfirmed = "restock_unconfirmed"`;
    - `CompensationFailed = "compensation_failed"`;
    - `CompensationRefused = "compensation_refused"`;
    - `CompensationUnconfirmed = "compensation_unconfirmed"`.
  - It also holds `IReadOnlyList<string> All`, with the five.
  - Each constant's XML doc gives its meaning, from contracts/outcomes-and-signal.md, Reasons.
- [X] T007 [P] In `NexusOps.Contracts/Messages/CompensateOrderMutationMessages.cs`, change the
  response to `OrderMutationCompensated(Guid CorrelationId, bool Success, string? FailureReason =
  null)`. The XML doc says why a reversal was refused, that the field is `null` on success, and that
  an older order-service omits it.
- [X] T008 [P] In `NexusOps.Contracts/Messages/OrderActionExecutionCompleted.cs`, append
  `string? ReconciliationReason = null`. It is one of `ReconciliationReasons`, set only when
  `Outcome` is `RequiresReconciliation`. Only the orchestrator publishes and consumes this message.
- [X] T009 [P] In `NexusOps.Contracts/Messages/NotificationRequested.cs`, add `"RequiresReconciliation"`
  to the doc comment's list of outcome strings (line 15). Nothing else changes: notification-service
  logs any string.
- [X] T010 Write `NexusOps.Tests/Contracts/OrderActionContractCompatibilityTests.cs` (FR-017). Use
  MassTransit's own serializer options (`SystemTextJsonMessageSerializer.Options`):
  - the four outcomes serialize as the numbers 0, 1, 2 and 3, and each round-trips, inside both an
    `OrderActionDecisionResult` and an `OrderActionExecutionCompleted`;
  - JSON of an `OrderMutationCompensated` without `failureReason`, and of an
    `OrderActionExecutionCompleted` without `reconciliationReason`, deserializes with the new field
    `null`. These are the shapes an older service sends;
  - `ReconciliationReasons.All` holds five distinct values.
- [X] T011 Foundation checkpoint.
  - Run `_handoff/030-lanes/ci-dotnet.sh /home/sleipnir/projects/NexusOps.worktrees/impl-030-foundation
    foundation`. It must pass.
  - Write `_handoff/030-impl/foundation.patch`, and `foundation-progress.md` with the test count,
    ending `LANE-foundation-030-DONE`.

**Checkpoint**: the contracts carry the new value, reasons and fields. Every existing test passes.

---

## Phase 3: User Story 1 — An approved action's outcome is true even when a leg is repeated (Priority: P1) 🎯 MVP

**Goal**: every leg recognises a repeat by the action's reference and answers with its first result,
and the saga ignores a repeated completion.

**Independent Test**: spec.md Story 1.
- Offline: each leg of an approved refund and of an approved cancellation is delivered two and three
  times, including after a lost answer, and ends as one delivery would (T043).
- On a real bus: a repeated execution ends `Executed` (T044).

### Tests (write first)

- [X] T012 [P] [US1] Lane A. Write `NexusOps.Tests/Orders/OrderMutationLedgerTests.cs` (FR-001–FR-003;
  contracts/leg-idempotency.md, `ExecuteOrderMutation`). Test `OrderMutationOverlay.Execute`
  directly, and `ExecuteOrderMutationConsumer` in the MassTransit harness, built as
  `ExecuteOrderMutationConsumerTests.cs` builds it:
  - a first delivery records its answer. Cover an applied refund, an applied cancellation, an
    ineligible order ("Order is already refunded."), an order not found, and an invalid amount;
  - a repeat with the same request returns an equal `OrderMutationExecuted`: the same `Success`,
    `FailureReason`, `PriorStatus` and `LineItems`. It changes nothing (`TryGet` shows the same
    override and refunded amount), and logs `order_mutation.replayed` at `Information`;
  - a repeat with another `OrderId`, `ActionType` or `Amount`:
    - answers `Success: false`, "This reference was already used for a different request.",
      `PriorStatus` `unknown` and no lines;
    - changes nothing and records nothing, so the original request still replays;
    - logs `order_mutation.key_conflict` at `Error`;
  - order ids compare case-insensitively: `ord-0003` repeats `ORD-0003`;
  - **a reply that throws.** Drive `Consume` with a `DispatchProxy` `ConsumeContext<ExecuteOrderMutation>`
    whose `RespondAsync` throws. `Consume` completes without throwing, `order_mutation.reply_failed`
    is logged at `Warning`, the change stays recorded, and a repeat replays it.

  Capture logs with `CapturingLoggerProvider`, registered with `.AddLogging(b => b.AddProvider(...))`
  as `WorkflowOrchestrator/BoundedReplyTests.cs:154` does.
- [X] T013 [P] [US1] Lane B. Extend `NexusOps.Tests/Inventory/ExecuteInventoryRestockConsumerTests.cs`
  (FR-001–FR-003; contracts/leg-idempotency.md, `ExecuteInventoryRestock`). The three existing tests stay.
  - a repeat with the same order and lines gets the stored answer, adds no delta, and logs
    `inventory_restock.replayed` at `Information`;
  - the same lines in another order, or with a SKU in another case, are the same request;
  - other lines, other quantities or another order:
    - answer `Success: false`, "This reference was already used for a different request.";
    - add no delta;
    - log `inventory_restock.key_conflict` at `Error`;
  - two deliveries of one reference, released together by a `Barrier`, at least 100 runs on fresh
    overlays: each line's delta is added once, and both get `Success: true`;
  - a reply that throws (a `DispatchProxy` context) does not fault. It logs
    `inventory_restock.reply_failed` at `Warning`, and the restock stays recorded.

  If a test calls `TryMarkProcessed`, move it to `Restock`.
- [X] T014 [P] [US1] Lane C. Extend `NexusOps.Tests/WorkflowOrchestrator/OrderActionSagaTests.cs` with
  D7's repeated completion (FR-013, spec Edge Cases).
  - **Setup.** Drive one action to `Completed` (`Executed`) and another to `Failed`
    (`FailedAndCompensated`), as the existing tests do. Then publish a second
    `OrderActionExecutionCompleted` for each.
  - **With the same outcome:**
    - the state, `ExecutionOutcome` and `CompletedAt` are unchanged;
    - no second `NotificationRequested` is published for the reference, and nothing faults;
    - `order_action.completion_ignored` is logged at `Information`.
  - **With a different outcome:** the same, but logged at `Warning`, naming the recorded outcome
    and the arriving one.

  Register `CapturingLoggerProvider` in the harness's service collection.

### Implementation

- [X] T015 [P] [US1] Lane A. Create `NexusOps.OrderService/Data/OrderMutationRecord.cs` (data-model.md
  §1).
  - The record: `sealed record OrderMutationRecord(Guid Reference, string OrderId, OrderActionType
    ActionType, decimal? Amount, bool Applied, OrderMutationOverride? PriorOverride,
    OrderMutationOverride? ResultingOverride, OrderMutationExecuted ExecuteAnswer)`.
  - Two more members, `(string OrderId, string RevertToStatus)? ReversalRequest` and
    `OrderMutationCompensated? ReversalAnswer`. They are set once, with `with`, under the overlay's
    lock.
  - `bool IsSameRequest(ExecuteOrderMutation message)`: the order id (case-insensitive), the action
    type and the amount all match.
- [X] T016 [US1] Lane A. In `NexusOps.OrderService/Data/OrderMutationOverlay.cs`, add the ledger (D1;
  FR-002, FR-004).
  - **One `Lock`** guards a `Dictionary<Guid, OrderMutationRecord>` and every write to the overrides.
    The overrides stay in their `ConcurrentDictionary`, so `TryGet` and `ApplyOverlay` read without
    the lock.
  - **`OrderMutationDecision Execute(ExecuteOrderMutation message, Order? seedOrder)`** returns the
    answer and a `LegDisposition`: `Applied`, `Refused`, `Replayed` or `KeyConflict`. Under the lock,
    in this order:
    1. a known reference replays, or conflicts. A conflict records nothing;
    2. a missing seed order is refused with today's "Order {id} was not found." and `PriorStatus`
       `unknown`;
    3. otherwise apply the current override to the seed order, and check eligibility. Move
       `IsEligible` here from the consumer, with its texts unchanged;
    4. check the refund amount, with today's text;
    5. on success, set the override exactly as today: a refund is `Refunded` with the amount, and a
       cancellation is `Cancelled`.

    Every decided answer is recorded, with its prior and resulting overrides.
  - **Keep `TryGet`**, and keep `Set` as a test seam that takes the lock. No consumer calls `Set`
    any more.
  - No eviction (data-model.md §1). Update the class's doc comment.
- [X] T017 [US1] Lane A. Logs, then the consumer.
  - Create `NexusOps.OrderService/Consumers/OrderMutationLog.cs`: a static partial class of
    `[LoggerMessage]`s, with the event names of data-model.md §6:

    | EventId | Level | Message |
    |---|---|---|
    | 3001 | `Information` | `order_mutation.replayed {Reference} {Operation}` |
    | 3002 | `Error` | `order_mutation.key_conflict {Reference} {Operation}` |
    | 3003 | `Warning` | `order_mutation.compensation_refused {Reference} {Refusal}` |
    | 3004 | `Error` | `order_mutation.compensation_mismatch {Reference}` |
    | 3005 | `Warning` | `order_mutation.reply_failed {Reference} {Operation}`, with the exception |

    `Operation` is `execute` or `reverse`.
  - Rewrite `NexusOps.OrderService/Consumers/ExecuteOrderMutationConsumer.cs`:
    - inject `ILogger<ExecuteOrderMutationConsumer>`;
    - find the seed order as today, outside the lock, then call `overlay.Execute`;
    - log a replay or a conflict;
    - send the answer with `RespondAsync`, outside the lock. If that throws, log `reply_failed` and
      return without rethrowing (contracts/leg-idempotency.md, "A failed reply does not fault");
    - update the class's doc comment.
- [X] T018 [P] [US1] Lane B. In `NexusOps.InventoryService/Data/InventoryMutationOverlay.cs` (D2):
  - replace `_processedCorrelationIds` and `TryMarkProcessed` with a ledger of
    `InventoryRestockRecord(Guid Reference, string OrderId, IReadOnlyList<(string Sku, int Quantity)>
    Lines, InventoryRestockExecuted Answer)`. The record goes in the same file, or in
    `NexusOps.InventoryService/Data/InventoryRestockRecord.cs`;
  - add `InventoryRestockDecision Restock(ExecuteInventoryRestock message)`, returning the answer and
    a disposition: `Applied`, `Replayed` or `KeyConflict`;
  - one `Lock` covers the lookup, the deltas and the record;
  - lines compare as a multiset: SKUs case-insensitively, in any order;
  - a conflict answers `Success: false`, "This reference was already used for a different
    request.", and records nothing;
  - keep `GetDelta` lock-free;
  - update the doc comments, including the one that calls the order mutation "naturally guarded".
- [X] T019 [US1] Lane B. Logs, the consumer, then the lane's checkpoint.
  - Create `NexusOps.InventoryService/Consumers/InventoryRestockLog.cs`:

    | EventId | Level | Message |
    |---|---|---|
    | 3011 | `Information` | `inventory_restock.replayed {Reference}` |
    | 3012 | `Error` | `inventory_restock.key_conflict {Reference}` |
    | 3013 | `Warning` | `inventory_restock.reply_failed {Reference}`, with the exception |

  - Rewrite `NexusOps.InventoryService/Consumers/ExecuteInventoryRestockConsumer.cs`:
    - inject `ILogger<ExecuteInventoryRestockConsumer>`;
    - call `overlay.Restock`, and log;
    - send the answer outside the lock, under the failed-reply rule.
  - **Checkpoint.** `ci-dotnet.sh <impl-030-inventory> inventory` passes. Write `inventory.patch`,
    and `inventory-progress.md` ending `LANE-inventory-030-DONE`.
- [X] T020 [P] [US1] Lane C. The saga ignores a repeated completion (D7).
  - Create `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSagaLog.cs`, with
    `order_action.completion_ignored {Reference} {RecordedOutcome} {ArrivingOutcome}` (EventId 3022).
    Its level is a `LogLevel` parameter.
  - In `OrderActionSaga.cs`, add `During(Completed, Failed,
    When(ExecutionCompleted).Then(LogIgnoredCompletion))`. It logs at `Information` when the arriving
    outcome equals `ExecutionOutcome`, and at `Warning` otherwise. It changes nothing.

**Checkpoint**: lane B is done. Lanes A and C have their US1 work, which T042 integrates, and T043 and
T044 prove the story end to end.

---

## Phase 4: User Story 2 — A reversal that failed is never reported as done, and an operator is told (Priority: P1)

**Goal**: an outcome the workflow cannot confirm is `RequiresReconciliation`, with a reason. It is the
same in all four places FR-010 names, and an error log and a counter signal it.

**Independent Test**: spec.md Story 2, offline. Make the stock release fail, then make the reversal
fail, be refused, or time out. Each case gives `RequiresReconciliation` everywhere, one error log and
one increment, and no claim that the order was reverted. A confirmed reversal stays
`FailedAndCompensated` (T021, T022). The runbook is documented in T049, and run in T053.

### Tests (write first)

- [X] T021 [P] [US2] Lane C. Extend `NexusOps.Tests/WorkflowOrchestrator/OrderActionExecutionConsumerTests.cs`
  with every row of the outcome table (FR-009, SC-003).
  - **Fakes**, beside the existing ones: an order consumer that throws; a restock consumer that
    throws; a reversal consumer that answers `Success: false` with a `FailureReason`; and one that
    throws. For a timeout, leave the leg's consumer unregistered (5 s each).
  - **Assert**, for each row: the published `OrderActionExecutionCompleted`'s `Outcome`,
    `ReconciliationReason` and exact `Detail` (contracts/outcomes-and-signal.md, Descriptions), and
    whether a reversal was sent.
  - **Rows:**
    - order timeout → `RequiresReconciliation`, `order_unconfirmed`, `PriorStatus` `unknown`, and no
      stock release;
    - order fault → `Failed`, with no reason;
    - restock timeout after a successful cancellation → `restock_unconfirmed`, and no reversal is
      sent;
    - restock fault → a reversal is sent;
    - reversal refused → `compensation_refused`, and the `Detail` quotes the `FailureReason`;
    - reversal faulted → `compensation_failed`;
    - reversal timed out → `compensation_unconfirmed`;
    - **the worst case** (FR-015, SC-007): order and restock fakes that answer after about 4.5 s, the
      restock faulting, and no reversal consumer. The completion is published in under 20 s.
  - **Another transport exception.** A request client that throws `InvalidOperationException` is
    unconfirmed, like a timeout. Use a `DispatchProxy` client, as `Bus/BoundedRequestTests.cs`'s
    `FakeRequestClient` does.
  - **The consume's own cancellation.** A `DispatchProxy` context with a cancelled token, and a
    client that throws `OperationCanceledException`: `Consume` throws, and nothing is published.

  The four existing tests keep their expectations.
- [X] T022 [US2] Lane C, after T014, which extends the same file. Extend
  `NexusOps.Tests/WorkflowOrchestrator/OrderActionSagaTests.cs` (FR-010, FR-011, SC-003).
  - **Storage and replies.** An approved action that completes `RequiresReconciliation`, with each of
    the five reasons:
    - ends in `Failed`, with `ExecutionOutcome`, `ReconciliationReason` and `ExecutionDetail` stored;
    - the approval reply carries the outcome and the `Detail`;
    - the `NotificationRequested` carries `"RequiresReconciliation"` and the `Detail`.
  - **Later decisions.** A later `Approve`, and a later `Reject`, each answer `AlreadyDecided` with
    the same outcome and the message `This action has already been decided. Outcome:
    RequiresReconciliation. <ExecutionDetail>`. A row with no stored detail, from before the
    upgrade, keeps `… Outcome: <value>.`.
  - **The signal.** Each case logs exactly one `order_action.reconciliation_required` at `Error`. The
    log names the reference, the order id, the action type and the reason. Each case also
    increments `nexusops.order_action.reconciliation_required` once, with tags `action_type` and
    `reason`. Neither carries the requester's or the decider's subject or name (`TestCallers.Alice`,
    `TestCallers.Bob`).
  - **No signal otherwise.** `Executed`, `Failed` and `FailedAndCompensated` produce no such log and
    no increment.

  Count measurements with a `MeterListener` scoped to the provider's `IMeterFactory`, as
  `AgentHost/ChatGuardrails/GuardrailObservabilityTests.cs` does. Register `AddOrderActionMetrics()`
  (T024) in this file's harness, and in `BoundedReplyTests.cs`'s.
- [X] T023 [P] [US2] Lane C. Extend `NexusOps.Tests/AgentHost/ApprovalEndpointTests.cs` (FR-010). A fake
  saga answer with `OrderActionExecutionOutcome.RequiresReconciliation` gives `200`, with the outcome
  and the message passed through unchanged.
  - `ApprovalTestHost` registers no `JsonStringEnumConverter`, so it writes the outcome as the number
    `3`. Assert that, as `OrdinaryOutcomes_Answer200_WithTheBodyUnchanged` (line 63) reads
    `decisionStatus` as a number. AgentHost's own converter (`NexusOps.AgentHost/Program.cs:24`)
    writes the name, `"RequiresReconciliation"`; T053 sees it live.
  - Correct that test's comment at line 73, "The enum travels as its number, as it always has": it
    holds for the test host only.

### Implementation

- [X] T024 [P] [US2] Lane C. Create `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionMetrics.cs`
  (FR-011; contracts/outcomes-and-signal.md, The signal), modelled on
  `NexusOps.AgentHost/Guardrails/ChatGuardrailMetrics.cs`:
  - `MeterName = "NexusOps.WorkflowOrchestrator.OrderAction"`;
  - a `Counter<long>`, `nexusops.order_action.reconciliation_required`, with unit `{action}`;
  - `void ReconciliationRequired(OrderActionType actionType, string reason)`, which adds 1 with the
    tags `action_type` (`refund` or `cancellation`) and `reason`;
  - `AddOrderActionMetrics(this IServiceCollection services)`, which calls `AddMetrics()`,
    `TryAddSingleton<OrderActionMetrics>()` and `AddOpenTelemetry().WithMetrics(m =>
    m.AddMeter(OrderActionMetrics.MeterName))`.

  Call `AddOrderActionMetrics` from `AddOrderActionSaga` in `ServiceCollectionExtensions.cs`, not from
  `Program.cs`. The configurator is an `IServiceCollection`, as verified at tasks time.
- [X] T025 [P] [US2] Lane C. In `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSagaState.cs`,
  add `public string? ExecutionDetail { get; set; }` and `public string? ReconciliationReason { get;
  set; }` (data-model.md §3), with doc comments. `OrderActionDbContext.cs` needs no mapping for two
  nullable strings. Confirm that the model snapshot maps them to `text` once T026 runs.
- [X] T026 [US2] Lane C, after T025. Generate the migration from the worktree's root:
  `DOTNET_ROOT=/home/sleipnir/.dotnet ~/.dotnet/tools/dotnet-ef migrations add
  AddExecutionDetailAndReconciliationReason --project NexusOps.WorkflowOrchestrator --context
  OrderActionDbContext --output-dir OrderAction/Migrations`.
  - If design time asks for connection strings, set dummy `ConnectionStrings__workfloworchestrator`
    and `ConnectionStrings__rabbitmq` values, with no credentials. `migrations add` never connects.
  - Check that `Up` adds exactly the two nullable `text` columns, that `Down` drops them, and that the
    model snapshot changes only by them.
- [X] T027 [US2] Lane C. Rewrite the leg handling in
  `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionExecutionConsumer.cs` (D5, the outcome table).
  - **Classify** each leg's result:
    - a response is an answer;
    - `RequestFaultException` is a confirmed failure;
    - `RequestTimeoutException`, and any other exception, is unconfirmed;
    - an `OperationCanceledException` while `context.CancellationToken.IsCancellationRequested` is
      rethrown, unclassified.

    Keep one `PerLegTimeout` of 5 s, and ask each leg once.
  - **Map** the results to the outcome table. Publish `OrderActionExecutionCompleted` with its
    `ReconciliationReason` (from `ReconciliationReasons`), and the `Detail` text of
    contracts/outcomes-and-signal.md:
    - `{why}` for a timeout is "the order service did not answer in time", "the inventory service did
      not answer in time" or "the order service did not answer the reversal in time";
    - `{why}` for another exception is "the request to the order service could not be completed", or
      the same for the inventory service;
    - `{reason}` is the restock's `FailureReason`, or "the inventory service reported a failure" for
      a fault.
  - **The reversal** reads `Success` and `FailureReason`, and swallows nothing any more:
    `CompensateOrderMutationAsync` returns its classified result.
  - An unconfirmed order leg keeps `PriorStatus` `unknown`. A restock that throws anything other
    than a fault no longer triggers a reversal.
  - Update the class's and the methods' doc comments. The "Best-effort" comment goes.
- [X] T028 [US2] Lane C, after T020, T024 and T025. In
  `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs` (FR-010, FR-011):
  - the constructor gains `OrderActionMetrics metrics`;
  - `HandleExecutionCompletedAsync` also stores `ExecutionDetail = context.Message.Detail` and
    `ReconciliationReason = context.Message.ReconciliationReason`;
  - when the outcome is `RequiresReconciliation`, it logs `order_action.reconciliation_required` and
    calls `metrics.ReconciliationRequired(...)`, once, before the reply. Add the log to
    `OrderActionSagaLog.cs`: `{Reference} {OrderId} {ActionType} {Reason}`, EventId 3021, `Error`. A
    missing reason is logged as `unknown`;
  - `AlreadyDecidedResult` returns `This action has already been decided. Outcome: {outcome}.
    {ExecutionDetail}` when a detail is stored, and today's text otherwise;
  - the row rests in `Failed` for every outcome but `Executed`, as today.

  Then run `NexusOps.Tests`, and add `AddOrderActionMetrics()` to every harness that resolves the
  saga.
- [X] T029 [P] [US2] Lane C. In `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs:74`, `/approve`'s
  `WithDescription` lists the four outcomes, `RequiresReconciliation` included, and says in one
  clause what it means.
- [X] T030 [US2] Lane C checkpoint. `ci-dotnet.sh <impl-030-saga> saga` passes. Write `saga.patch`, and
  `saga-progress.md` with the test count and the migration's file names, ending
  `LANE-saga-030-DONE`.

**Checkpoint**: every outcome is honest offline, and the signal fires once per
`RequiresReconciliation` outcome.

---

## Phase 5: User Story 3 — A reversal undoes only the change it names (Priority: P2)

**Goal**: order-service reverses only its own recorded change, restores exactly what that change
replaced, and refuses anything else, saying why.

**Independent Test**: spec.md Story 3. Offline, every row of the reversal table (T031). On a real
bus, a reversal for a change never made is refused, and changes nothing (T045).

### Tests (write first)

- [X] T031 [P] [US3] Lane A. Write `NexusOps.Tests/Orders/CompensateOrderMutationConsumerTests.cs`, one
  test per row of the reversal table (FR-006–FR-008, SC-004). Each asserts `Success`, `FailureReason`, the order's override
  afterwards, and the log.
  - **Row 8:**
    - a cancellation's reversal restores the prior override exactly, or removes the entry;
    - a refund's reversal also restores the refunded amount to the seed's;
    - the status name compares case-insensitively (`processing`).
  - **Rows 3–7:**
    - an unknown reference;
    - another order;
    - a recorded refusal;
    - `RevertToStatus` `"6"`, or another status name: a mismatch, at `Error`;
    - an order changed since, set through the `Set` seam.
  - **Rows 1–2:**
    - a repeated reversal replays the first answer, after a refusal too;
    - a reversal with another order or status, for a reference already reversed, is a key
      conflict.
  - **A reply that throws** does not fault, and logs `reply_failed` with operation `reverse`.

### Implementation

- [X] T032 [US3] Lane A. Add `OrderCompensationDecision Compensate(CompensateOrderMutation message)` to
  `NexusOps.OrderService/Data/OrderMutationOverlay.cs` (D3).
  - It runs under the same lock as `Execute`, and decides by the first matching row of the reversal
    table, with its exact texts.
  - It returns the answer and a disposition: `Applied`, `Replayed`, `KeyConflict`, `Refused` or
    `Mismatch`. A refusal also carries its code: `unknown_reference`, `different_order`,
    `nothing_applied` or `order_moved_on`.
  - It compares `RevertToStatus` with the record's prior status name as a string, ignoring case, and
    never parses it.
  - Rows 4–8 store the request and the answer on the record.
- [X] T033 [US3] Lane A. Rewrite `NexusOps.OrderService/Consumers/CompensateOrderMutationConsumer.cs`:
  - inject `ILogger<CompensateOrderMutationConsumer>`, and call `overlay.Compensate`;
  - log `replayed`, `key_conflict`, `compensation_refused` (with its code) or
    `compensation_mismatch`;
  - send the answer outside the lock, under the failed-reply rule;
  - update its doc comment: it no longer sets whatever status it is told.

**Checkpoint**: no reversal changes an order it did not change, offline.

---

## Phase 6: User Story 4 — Two actions on one order cannot both apply (Priority: P2)

**Goal**: two changes to one order are serialised, so the second is checked against the first's
result.

**Independent Test**: spec.md Story 4. Offline, at least 100 concurrent runs (T034).

### Tests (write first)

- [X] T034 [P] [US4] Lane A. Write `NexusOps.Tests/Orders/OrderMutationConcurrencyTests.cs` (FR-004,
  SC-005).
  - **Two actions.** A refund and a cancellation of one order, each with its own reference, released
    together by a `Barrier(2)` on two threads calling `Execute`. Use ORD-0003, which is eligible for
    both on `FixedTimeProvider.Default`'s date. Run 200 times, on fresh overlays:
    - exactly one succeeds in every run;
    - the order's final override is the winner's;
    - the loser's `FailureReason` is the eligibility text for the winner's state: "Cannot cancel a
      refunded order." or "Cannot refund a cancelled order.".
  - **One leg twice.** Two deliveries of one leg, with the same reference and request, released
    together, 200 runs: the change applies once, both answers are equal, and exactly one is
    `Replayed`.

### Implementation

- [X] T035 [US4] Lane A. Run T034.
  - A run where both actions apply means a step of T016 runs outside the lock. Fix it in
    `OrderMutationOverlay.cs`, never by weakening the test.
  - **Lane A checkpoint.** `ci-dotnet.sh <impl-030-order> order` passes. Write `order.patch`, and
    `order-progress.md` ending `LANE-order-030-DONE`.

**Checkpoint**: lane A is done.

---

## Phase 7: User Story 5 — One failing message does not hold up other approvals (Priority: P2)

**Goal**: a message that fails after its retries is set aside in its endpoint's `_error` queue. It no
longer loops on a refused fault declare (D8; FR-013, FR-016).

**Independent Test**: spec.md Story 5.
- Offline, the rights and the endpoint setting (T036, T037, T039).
- On a real bus, a poisoned message is set aside while an approval executes once (T046), and a
  failing request returns its fault within 5 s (T047).

### Tests (write first)

- [X] T036 [P] [US5] Lane D. In `NexusOps.Tests/Bus/IsolationRightsTests.cs`,
  `Read_matches_only_own_endpoints_consumed_exchanges_and_own_reply_endpoint` (line 50) now expects
  each MassTransit owner to read its own `_error` and `_skipped` names. Drop the filter at line 53.
  Raw clients (notification-service) still have none, and no participant reads another's (FR-016).
- [X] T037 [P] [US5] Lane D. Write `NexusOps.Tests/Bus/OrchestratorFaultPublishingTests.cs`. It proves,
  offline, that every receive endpoint of the orchestrator's bus has `PublishFaults = false`, both
  manual saga endpoints included.
  - **Try first:** resolve the bus from `AddWorkflowOrchestratorBus`, with a dummy
    `ConnectionStrings:rabbitmq`, without starting it. Read each endpoint's setting from its
    configuration or its probe result.
  - **If MassTransit exposes no such view:**
    - put the setting in one `public static` method of `WorkflowOrchestratorBus`, called by the
      endpoint callback and by both manual endpoints;
    - test that method on a recording `DispatchProxy` configurator;
    - test that the registration includes the callback: resolve
      `IEnumerable<IConfigureReceiveEndpoint>`, and run each on the proxy.

  Record which approach was used in the progress file.

### Implementation

- [X] T038 [US5] Lane D. In `NexusOps.Messaging/BusTopology/RightsGenerator.cs:68-72`, add
  `owner.Read.Add(pair)` beside `Configure` and `Write` for each `_error`/`_skipped` pair, still for
  MassTransit owners only. Add a comment saying why: MassTransit binds `<endpoint>_error` to its
  exchange, and RabbitMQ allows a bind only with read on the source exchange (D8, V1).
- [X] T039 [US5] Lane D, after T038. Regenerate `NexusOps.Tests/Bus/Snapshots/rabbitmq-rights.txt` with
  `NEXUSOPS_UPDATE_SNAPSHOT=1 dotnet test --filter RabbitMqRightsGeneratorTests`, then review the diff.
  - Only the `read` lines of `workflow-orchestrator`, `order-service`, `inventory-service` and
    `product-service` change. Each gains only its own `_error` and `_skipped` names.
  - Paste the diff into the progress file.
  - `ExecutionRightsTests`, `HumanAuthorityRightsTests` and `DefinitionsDocumentTests` pass unchanged.
- [X] T040 [US5] Lane D. In `NexusOps.WorkflowOrchestrator/Messaging/WorkflowOrchestratorBus.cs`, set
  `PublishFaults = false` on every receive endpoint (D8):
  - `x.AddConfigureEndpointsCallback((context, name, e) => e.PublishFaults = false)` inside
    `AddMassTransit`, before `UsingRabbitMq`;
  - and explicitly in the two manually configured endpoints, `OrderActionSagaState` and
    `OrderInvestigationSagaState`, directly or through T037's method, whether or not the callback
    reaches them.

  Add a comment: no participant may configure `MassTransit:Fault--…` exchanges, nothing consumes
  `Fault<T>` events, and a request's fault still goes to its response address. The retry policy and
  the outboxes are unchanged.
- [X] T041 [US5] Lane D checkpoint. T036, T037 and T039 pass, and `ci-dotnet.sh <impl-030-faults>
  faults` passes. Write `faults.patch`, and `faults-progress.md` ending `LANE-faults-030-DONE`.

**Checkpoint**: lane D is done. The rights and the endpoint setting are pinned offline.

---

## Phase 8: Integration and the real bus

**Purpose**: put the lanes together in the main worktree, then prove US1, US3 and US5 across services:
offline, and on a real broker under 028's rights.

- [X] T042 Integrate (Live, main worktree), after T003 and the five lanes' sentinels.
  - Apply `foundation.patch`, then `faults.patch`, `inventory.patch`, `order.patch` and
    `saga.patch`, in that order.
  - After each, run `ci-dotnet.sh /home/sleipnir/projects/NexusOps <tag>`. A conflict or a failure
    goes back to the owning lane, and is never fixed by weakening a test.
  - Write `_handoff/030-impl/integrated.patch`. Create the worktree `impl-030-it` at the same base,
    with that patch applied, for lane E.
  - Write lane E's brief, `_handoff/030-impl/brief-it.md`, as T004 describes, and launch it
    (claude-sonnet-5-5, high). It delivers `it.patch`, and `it-progress.md` ending `LANE-it-030-DONE`.

  The user may instead commit the integrated code at this point, with `/conventional-commit`. Lane E
  then starts from that commit.
- [X] T043 [US1] Lane E. Write `NexusOps.Tests/WorkflowOrchestrator/OrderActionRepeatTests.cs` (FR-005,
  SC-001).
  It promotes cases H1a–H1d of the spike's
  `_handoff/030-mutation-legs-spike-scratch/harness/SpikeTests.cs`, with their assertions inverted.
  - **One harness** holds the real `ExecuteOrderMutationConsumer`, `ExecuteInventoryRestockConsumer`,
    `CompensateOrderMutationConsumer`, `OrderActionExecutionConsumer` and `OrderActionSaga`
    (in-memory repository), with `AddBusReplies` and `AddOrderActionMetrics`.
  - **Cases:**
    - a refund's execution delivered two and three times: every completion is `Executed`, and the
      order is refunded once, at the original amount (H1a);
    - a cancellation's execution delivered twice: every completion is `Executed`, and each line's
      stock is released once (H1b);
    - a publish failure that makes the whole executor retry ends `Executed`, with the order refunded
      once (H1c);
    - the saga, already `Completed`, ignores the repeat's completion, and publishes one
      notification (H1d);
    - the lost answer: the first execution's completion never reaches the saga, and a repeat still
      records `Executed`.
- [X] T044 [US1] Lane E. Create `NexusOps.IntegrationTests/MutationLegIntegrityTests.cs`, in the
  fixture's collection, with case 1 of quickstart.md §2 (FR-019).
  - **Fixture.** Extend `WorkflowOrchestratorFixture`'s `OrderActionRow` and
    `ReadOrderActionRowAsync` with `ExecutionOutcome` and `ReconciliationReason`.
  - **A test bus.** Add a helper that builds a second test bus under `workflow-orchestrator`'s
    identity, in its own service provider. It takes
    `GetBusConnectionStringAsync(BusParticipant.WorkflowOrchestrator)` and uses `UseNexusOpsHost`.
  - **A tap.** Under the same identity, tap `OrderActionExecutionCompleted` with a queue named
    `workflow-orchestrator_bus_it030-<guid>`, bound to the message type's exchange. The orchestrator
    may read that exchange, and owns its `_bus_` names.
  - **The case.**
    1. Request and approve a refund on `SeedDataConstants.Ord0010`, as the existing tests do: alice
       requests, and bob approves. The tap sees one `Executed` completion.
    2. Publish a second `BeginOrderActionExecution` for the same reference, with the test bus.
    3. The tap's second completion for the reference is `Executed` too. The row stays
       `Completed`/`Executed`, and `GET /orders/ORD-0010` shows the original refunded amount, once.
- [X] T045 [US3] Lane E, after T044. Case 2 in `NexusOps.IntegrationTests/MutationLegIntegrityTests.cs`
  (FR-019, SC-004).
  - With the test bus, send `CompensateOrderMutation(<a new reference>, SeedDataConstants.Ord0009,
    "Pending")` as a request (`IRequestClient<CompensateOrderMutation>`).
  - The answer is `Success: false`, with `FailureReason` "No change is recorded for this
    reference.".
  - `GET /orders/ORD-0009` is still `cancelled`.
- [X] T046 [US5] Lane E, after T045 and T001. Case 3 in
  `NexusOps.IntegrationTests/MutationLegIntegrityTests.cs` (FR-013, FR-015, FR-019, SC-009).
  1. Request a refund on `SeedDataConstants.Ord0011`.
  2. Inject T001's published poison with the test bus.
  3. Approve the refund.

  The approval answers `Executed` within 25 s, the row is `Completed`/`Executed`, and the order is
  refunded once. The poison is in its endpoint's `_error` queue: a passive declare of that queue,
  with its owner's credential, returns the message count. No `access_refused` line appears in the
  broker's log from the case's start: read the rabbitmq resource's console log through
  `ResourceLoggerService.WatchAsync`, and fail with a clear message if it cannot be read.
- [X] T047 [US5] Lane E, after T046. Case 4 in `NexusOps.IntegrationTests/MutationLegIntegrityTests.cs`
  (FR-013, FR-019, SC-009).
  1. Request a refund on `SeedDataConstants.Ord0009`.
  2. Send T001's request poison, with the fixture's `agent-host` request client.
  3. Then reject the refund as bob.

  - The caller gets its fault (`RequestFaultException`) in under 5 s. Measure it.
  - The message is in its endpoint's `_error` queue.
  - Before the rejection, the action is still `AwaitingApproval`, and bob's rejection answers
    `Rejected`.
  - ORD-0009 stays `cancelled`.
- [X] T048 Live. Apply lane E's patch, `it.patch`, to the main worktree, and run
  `ci-dotnet.sh /home/sleipnir/projects/NexusOps it --it`: the whole suite, with
  `--blame-hang-timeout 10m`.
  - A failure goes back to the owning lane.
  - Restore `frontend/package-lock.json`.
  - Record the counts: the existing 26 integration tests pass unchanged, and so do the 4 new ones
    (FR-014, SC-007).

**Checkpoint**: every story is proven, offline and on a real broker.

---

## Phase 9: Polish & verification

- [X] T049 [P] Docs. Update `README.md` (FR-012, FR-017, FR-021, SC-006):
  - **`### OrderActionSaga`** (line 368):
    - the four outcomes, and what each means;
    - a "When an action needs reconciliation" subsection, from contracts/outcomes-and-signal.md: the
      signal (the `Error` log, and the counter with its tags), the runbook's two queries, the
      per-reason table, and the ACC-1 note that a domain-service restart resets the orders and the
      ledgers;
    - one paragraph on failed messages: they are set aside in `<endpoint>_error`, thanks to the read
      right and `PublishFaults = false`;
    - an "Upgrading to this version" paragraph with research D11's order: the broker definitions,
      then the domain services, AgentHost, and the orchestrator. Keep it separate from feature 025's
      paragraph.
  - **Line 388**, which lists the outcomes, and every other place that lists them
    (`grep -n FailedAndCompensated README.md`).
  - **`## Testing`** (line 392): the new offline and real-bus tests.
  - **`## Key Design Decisions`**: an outcome the workflow cannot confirm is reported as
    `RequiresReconciliation`, never as done.
- [X] T050 Docs, after T053, since it needs the drill's results. Update `CLAUDE.md`:
  - **Current Build State:** a feature 030 entry, first under Implemented, in 028's shape:
    - what changed;
    - the live verification, before and after, from T053;
    - the non-obvious findings: a bind needs read on the source exchange (research V1);
      `PublishFaults = false` alone makes a hot loop; a fault means nothing was applied only
      because a failed reply does not fault; and the signal is at-least-once;
    - the residual risk: an execution that never completes stays `Executing` until the expiry
      exists, and ACC-1;
    - the test counts from T052.
  - **Configuration:** a reconciliation paragraph after the bus troubleshooting bullet. An
    `order_action.reconciliation_required` alert leads to runbook query 1 in README.md. An action
    executing for more than two minutes leads to query 2, and to the orchestrator's `_error`
    queues. It names the five reasons and what each query finds (FR-021).
  - **Architecture**, and every other sentence that lists the execution outcomes
    (`grep -n FailedAndCompensated CLAUDE.md`), gains `RequiresReconciliation`. Feature 006's bullet
    keeps its text, and gains a correction note in the established form, **Correction (2026-12-…,
    branch `030-mutation-leg-integrity`):**, naming REL-4 and REL-5.
  - **Flagged: Constitution Tensions**, tension 5: one clause naming this feature's domain-bound
    additions: the outcome value and its reasons, the two optional message fields, and the saga's
    two columns.
  - **The `NexusOps.Tests` and `NexusOps.IntegrationTests` bullets:** the new tests and counts.

  Do not touch ISSUES.md, or ROADMAP.md (its line 55 is feature 006's completion record).
- [X] T051 Security sweep. Run `git diff f6faede -- . ':!specs'` and `git status`, then check, and
  record in `_handoff/030-impl/sweep.md`:
  - no password, `amqp://` URI with credentials, token or `secrets.json` content in any tracked or
    new file;
  - no new log message, metric tag or column carries a requester, a decider, a name or a subject;
  - `NexusOps.Contracts/Messages/` changes only by the two optional fields and a doc comment, and no
    message type is added: `NexusOps.Contracts/Bus/BusDeclaration.cs` is unchanged;
  - exactly one new migration, adding two nullable columns;
  - `appsettings*.json`, `NexusOps.ServiceDefaults/`, `notification-service/`, `.github/workflows/`
    and `NexusOps.WorkflowOrchestrator/Program.cs` are unchanged;
  - the only change to the rights snapshot is the four owners' read on their own `_error` and
    `_skipped` names, and it holds no `.*` permission.
- [X] T052 Full verification, in the main worktree, with nothing else running.
  - Run `ci-dotnet.sh /home/sleipnir/projects/NexusOps final --it`: the restore, the Release build,
    the `NexusOps.deployable.slnf` tests, `--validate-only`, and the integration build and run.
  - Run `npm run typecheck` in `notification-service/`.
  - Restore `frontend/package-lock.json`.
  - Record the counts against the baselines: 530 offline, 26 integration (FR-014, SC-007).
- [X] T053 Live drill, **after** half, on the integrated code, with the same volumes as T002 and T003
  (FR-020, SC-002, SC-006, SC-008).
  - Write `_handoff/030-drill/drill-after.sh`. Run D3, N, D1, D2 and D4 in their "After" column,
    then step U, on the refund T003 left pending.
  - Record the dashboard's logs, and the metric's value, by hand at the steps that name them.
  - Run runbook query 1: D2's reference must be listed, with `restock_unconfirmed`. Run query 2.
    Record both queries' rows.
  - Run quickstart.md §3's checks (SC-008) on the after log, the probe output and the notes.
  - Stop the AppHost, and restore `frontend/package-lock.json`.
- [X] T054 Write `specs/030-mutation-leg-integrity/summary.md`:
  - the before and after table, from T002, T003 and T053;
  - the test counts, from T052;
  - F0's verdict;
  - every deviation from the plan, with its reason;
  - the residual risk: an execution that never completes, a restart under ACC-1, and the
    at-least-once signal.
- [X] T055 Draft `_handoff/030-register-followup.md` for the post-merge plain-git register branch, not
  ISSUES.md itself (research D15):
  - REL-4, REL-5 and REL-11 → `fixed-in-#NN`, each with a fix note;
  - SEC-6's fix note amended with the read grant and the `PublishFaults` correction;
  - a new entry for an execution that never completes, to be decided with REL-3;
  - REL-1 gains that the legs are now idempotent, so a bounded retry is safe, and only the budget
    (QUA-3) remains;
  - QUA-7 gains this feature's domain-bound additions.
- [X] T056 Final review:
  - no `TODO`, and no debugging leftovers;
  - every task above is `[X]`;
  - the plan's Complexity Tracking and Constitution Check still hold;
  - `CLAUDE.md`'s Active Feature Plan names 030;
  - `/speckit-analyze` runs again on the implemented feature, since the constitution lists analyze
    after implement;
  - `.vscode/` and `frontend/package-lock.json` are not staged.

---

## Dependencies & Execution Order

### Phase dependencies

- **Phase 1:** T001, T002 and T004 start at once. T003 needs T001 (its poison) and T002 (the same
  volumes).
- **Phase 2:** T005–T009 run in parallel, then T010, then T011.
- **Phases 3–7** (the lanes):
  - lane B (T013, T018, T019) and lane D (T036–T041) need only T004;
  - lane A (T012, T015–T017, then T031–T035) and lane C (T014, T020, then T021–T030) start from
    T011's patch;
  - within lane C: T022 follows T014 (same file), T026 follows T025, and T028 follows T020, T024 and
    T025.
- **Phase 8:**
  - T042 needs T003, T011, T019, T030, T035 and T041;
  - T043 and T044 need T042;
  - T045 follows T044, and T046 follows T045 (same file). T046 and T047 also need T001;
  - T048 needs T043–T047.
- **Phase 9:** T049, T051 and T052 follow T048. T053 follows T052. T050 and T054 follow T053. T055
  can run any time after T048. T056 is last.

### Story dependencies

- **US1** is the MVP. Lanes A, B and C each hold part of it, and T043 and T044 prove it end to end.
- **US2** shares only lane C's files with US1: T014 comes before T022, and T020 before T028.
- **US3 and US4** build on lane A's ledger (T016).
- **US5** shares no code with US1–US4. Its real-bus cases (T046, T047) run on the integrated code.

### Lanes (herdr, one worktree each; workers never commit or write memory)

| Lane | Worktree | Model, effort | Tasks | Files owned |
|---|---|---|---|---|
| F0 | `spike-030` (read only), and `_handoff/030-f0/` | claude-opus-5-5, high (`spike030`, `w11`) | T001 | the scratch only |
| Live | main | orchestrator | T002, T003, T042, T048, T052, T053 | none: runs the AppHost, the drill and the Docker tests, and applies the patches |
| Foundation | `impl-030-foundation` | claude-sonnet-5-5, low | T005–T011 | `NexusOps.Contracts/Dtos/{OrderAction,ReconciliationReasons}.cs`, the three message files of T007–T009, `NexusOps.Tests/Contracts/**` |
| A: order | `impl-030-order` | claude-sonnet-5-5, high | T012, T015–T017, T031–T035 | `NexusOps.OrderService/{Data,Consumers}/**`, `NexusOps.Tests/Orders/**` |
| B: inventory | `impl-030-inventory` | claude-sonnet-5-5, medium | T013, T018, T019 | `NexusOps.InventoryService/{Data,Consumers}/**`, `NexusOps.Tests/Inventory/**` |
| C: saga | `impl-030-saga` | claude-sonnet-5-5, high | T014, T020–T030 | `NexusOps.WorkflowOrchestrator/OrderAction/**`, `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`, `NexusOps.Tests/WorkflowOrchestrator/{OrderActionExecutionConsumer,OrderActionSaga,BoundedReply}Tests.cs`, `NexusOps.Tests/AgentHost/ApprovalEndpointTests.cs` |
| D: faults | `impl-030-faults` | claude-sonnet-5-5, medium | T036–T041 | `NexusOps.Messaging/BusTopology/RightsGenerator.cs`, `NexusOps.WorkflowOrchestrator/Messaging/WorkflowOrchestratorBus.cs`, `NexusOps.Tests/Bus/**`, the snapshot included |
| E: integration | `impl-030-it`, from T042 | claude-sonnet-5-5, high | T043–T047 | `NexusOps.IntegrationTests/**`, `NexusOps.Tests/WorkflowOrchestrator/OrderActionRepeatTests.cs` |
| Docs | main, after T048 | claude-sonnet-5-5, medium, or the orchestrator | T049, T050, T054, T055 | `README.md`, `CLAUDE.md`, `summary.md`, the register draft |

- Lanes B and D start at T004. Lanes A and C start from Foundation's patch, as in 021, 025 and 028.
- Only the Live lane runs the AppHost, the drill or the Docker-based tests, one at a time. Lane E
  writes the integration tests, and runs only the offline suite.
- The main worktree's code stays at master `418c036` until T002 and T003 are done. T042 is the first
  change to it.

---

## Parallel Example

```text
# At once:
F0 (spike030):  T001
Live:           T002 → (once T001 is done) T003
Foundation:     T005–T009 [P] → T010 → T011
Lane B:         T013 [P], T018 [P] → T019
Lane D:         T036 [P], T037 [P] → T038 → T039 → T040 → T041
# From T011's patch:
Lane A:         T012 [P], T015 [P] → T016 → T017 → T031 → T032 → T033 → T034 → T035
Lane C:         T014, T021 [P], T023 [P] → T022 → T020 → T024 [P], T025 [P] → T026 → T027 → T028 → T029 → T030
# Then:
Live:           T042 → lane E: T043, T044 → T045 → T046 → T047 → Live: T048 → T052 → T053
Docs:           T049 [P], T051, T055 → T050, T054 → T056
```

---

## Implementation Strategy

### MVP first (US1)

Phases 1–2, then US1: lanes A, B and C's US1 tasks, integrated by T042, and proven by T043 and T044.
A repeat then reports the truth: when the money moved, the record, the approval answer and the
notification all say `Executed`. That closes REL-5's worst effect, and could merge alone if the rest
slipped.

### Incremental delivery

1. **US1:** repeats report the truth (REL-5).
2. **US2:** an outcome the workflow cannot confirm is `RequiresReconciliation`, with the signal
   (REL-4).
3. **US3:** a reversal is decided by its reference (REL-11).
4. **US4:** concurrent actions on one order are serialised.
5. **US5:** failed messages are set aside again (028's regression).
6. **Polish:** the docs, the sweep, the full verification, the after drill, the summary and the
   register draft.

## Notes

- **The register.** ISSUES.md is edited only on the post-merge register branch. T055 drafts it.
- **Timeouts as symptoms.** A real-bus test that times out, instead of failing with a clear error,
  usually means a missing grant (028's D7). Read the broker log for `access_refused` before changing
  any timeout.
- **The before drill's poison** loops until it is purged (T003). Purge it, or the after run starts
  with it.
- **Amended after F0** (2026-12-23):
  - question 6 found the same loop at the domain services' endpoints, so lane D's T037 and T040 also
    cover `OrderServiceBus.cs`, `InventoryServiceBus.cs` and `ProductServiceBus.cs`, with the shared
    `DisableFaultPublishing` helper moved to `NexusOps.Messaging` (contracts/failed-messages.md);
  - D4's "Before" row in quickstart.md names `MassTransit:ReceiveFault`, as observed.
- **Amended after `/speckit-analyze`** (2026-12-10):
  - T001 gains question 6 (C1);
  - T002's check excludes `.specify` (U1);
  - T021 gains the worst case (G1);
  - T046's broker-log check is required (G2);
  - T050 names the reasons (I3);
  - T051 covers `.github/workflows/` (G3);
  - T056 re-runs the analysis (C2).
- **Commits.** The user commits, with `/conventional-commit`: this file now, and the code at T042 or
  at the end. If REL-4, REL-5 or REL-11 has a GitHub issue, the feature commit's body carries
  `Closes #N`.
