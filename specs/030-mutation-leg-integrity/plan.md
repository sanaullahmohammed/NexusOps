# Implementation Plan: Mutation-Leg Integrity

**Branch**: `030-mutation-leg-integrity` | **Date**: 2026-12-10 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/030-mutation-leg-integrity/spec.md`, clarified 2026-12-10.

## Summary

This closes ISSUES.md REL-5, REL-11 and REL-4. It also fixes a regression from feature 028 that the
design spike found. Today an approved refund or cancellation can be recorded with an outcome that
did not happen:
- a repeated leg reports a real refund as failed;
- a failed reversal is reported as done;
- a reversal applies whatever status it is told;
- two actions on one order can both apply.

After this feature, every leg recognises a repeat, and a reversal undoes only its own change. An
outcome the workflow cannot confirm is reported as exactly that, with a signal
([research.md](research.md)):

1. **The order legs recognise a repeat (D1).**
   - order-service keeps a ledger of the changes it decided, inside `OrderMutationOverlay`. Each
     entry is keyed by the action's reference: the saga's `CorrelationId`, which every leg already
     carries.
   - Checking eligibility, applying the change and recording it happen under one lock. A repeat
     gets its first answer back, unchanged.
   - A reference reused for a different request is refused and logged.
   - The same lock serialises two changes to one order, so the second is checked against the
     first's result (User Story 4).
2. **The stock release recognises a repeat (D2).** inventory-service records and applies a restock
   under one lock, and refuses a reference reused with different lines.
3. **A reversal undoes only its own change (D3).**
   - `CompensateOrderMutation` is handled by reference. order-service restores the exact overlay
     entry recorded before the change, status and refunded amount, and only while the order is
     still in the state the change produced.
   - Otherwise it refuses, changes nothing, and says why in a new optional `FailureReason` on
     `OrderMutationCompensated`.
   - The message's existing `RevertToStatus` becomes a cross-check. A mismatch, or a numeral, is
     refused.
4. **Honest outcomes, and a signal (D4 to D6).**
   - `OrderActionExecutionOutcome` gains `RequiresReconciliation = 3`, with five reasons.
   - The execution consumer classes each leg's answer as confirmed or unconfirmed
     ([data-model.md](data-model.md)). It reports `FailedAndCompensated` only when the reversal
     answered success, and passes the reason on its completion.
   - The saga stores the description and the reason in two new nullable columns (one migration),
     and rests the row in `Failed`. `/approve` answers `200` with the outcome, a later "already
     decided" answer repeats the stored description, and the notification carries the outcome.
   - When the saga records the outcome, it logs `order_action.reconciliation_required` at `Error`
     and increments a counter on a new meter.
5. **A repeated completion is ignored (D7).** In `Completed` and `Failed`, the saga ignores a second
   `OrderActionExecutionCompleted`. It logs it as `order_action.completion_ignored`, at `Warning`
   when its outcome differs.
6. **Failed messages are set aside again (D8).** Since feature 028, a message that fails after its
   retries is never set aside, and loops. The fix has two parts:
   - the rights generator grants each endpoint owner read on its own `<endpoint>_error` and
     `<endpoint>_skipped` names;
   - the orchestrator's receive endpoints stop publishing fault events (`PublishFaults = false`), and, amended after F0 question 6, so do the three domain services' (contracts/failed-messages.md).
7. **Tests** ([quickstart.md](quickstart.md) §2).
   - Offline:
     - the ledger;
     - the reversal table;
     - concurrency;
     - the restock check;
     - the outcome mapping;
     - the saga's storage, replies and duplicate handling;
     - the rights.
   - On the real bus, push to master only:
     - a repeat ends `Executed`;
     - a forged reversal is refused;
     - a poisoned message is set aside while an approval still executes;
     - a failing request gets its fault within five seconds.
8. **Docs and register.**
   - README.md and CLAUDE.md gain the outcomes, the signal and the reconciliation runbook with its
     two queries (FR-021).
   - CLAUDE.md's tension 5 gains one clause naming this feature's domain-bound additions.
   - ISSUES.md is not edited in this PR. After merge, a plain-git register branch:
     - marks REL-4, REL-5 and REL-11 fixed;
     - records the failed-message regression as found and fixed;
     - adds the stuck-execution entry, decided with REL-3.
9. **A before-and-after live drill** ([quickstart.md](quickstart.md) §3).

There is no new message type and no new bus participant. Every contract change is additive:
- one enum value;
- one optional field on a response;
- one optional field on an internal message.

## Technical Context

**Language/Version**: C# 14 / .NET 10. There is no TypeScript change: notification-service already
logs any outcome string (`amqpConsumer.ts:22`, `outcome: string`).

**Primary Dependencies**, all unchanged:
- MassTransit 8.5.12 and `MassTransit.RabbitMQ`;
- EF Core with Npgsql, gaining one additive migration;
- `System.Diagnostics.Metrics` through `IMeterFactory`, exported by ServiceDefaults' OpenTelemetry;
- RabbitMQ 4.3 (`rabbitmq:4.3-management`).

**Storage**:
- **PostgreSQL** (`OrderActionSagaState`):
  - two new nullable text columns, `ExecutionDetail` and `ReconciliationReason`, added by migration
    `AddExecutionDetailAndReconciliationReason`;
  - `ExecutionOutcome` is already a text column, so the new value needs no migration;
  - rows written before the upgrade keep `NULL` in both columns.
- **In memory** (ACC-1):
  - the ledgers live in the domain services, beside the overlays they describe, so a restart loses
    both together;
  - there is no eviction: a record evicted while its change stays would bring back the false
    replay.

**Testing**:
- `NexusOps.Tests`: xUnit and the MassTransit in-memory harness, offline and credential-free;
- `NexusOps.IntegrationTests`: `Aspire.Hosting.Testing`, real RabbitMQ and PostgreSQL under 028's
  rights, push to master only;
- every Docker test run is given a hang bound (`--blame-hang-timeout 10m`).

**Target Platform**: Local Aspire with Docker; CI on GitHub Actions.

**Project Type**: A distributed .NET service set orchestrated by Aspire.

**Performance Goals**: No new targets.
- The legs' worst case stays at 15 s, under `/approve`'s 25 s (FR-015).
- order-service's lock is held for microseconds, and never across a send.

**Constraints**:
- the domain services stay in memory (ACC-1);
- 028's rights stay least-privilege. The one new right is each endpoint owner's read on its own
  `_error` and `_skipped` names (FR-016);
- no new message type, so no new bus-declaration row;
- no retry of a timed-out leg, no scheduler and no endpoint (Clarifications);
- no identity, token or credential in any new log, metric, column or drill output (SC-008);
- CI stays credential-free, and agents never read secrets.

**Scale/Scope**:
- 3 legs and 5 reconciliation reasons;
- about 20 production files, 3 of them new, and one migration;
- about 12 test classes, 6 of them new, and one new integration test class;
- the spike sized the work as M (ledger), S (reversal), S–M (outcomes), S (saga, docs) and
  S (failed messages).

No NEEDS CLARIFICATION remains. One item is verify-first: which poisoned messages the real-bus test
and the drill use (work stream F0).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

- [x] **I. Cognition/Durability boundary.** No prompt, tool or agent behaviour changes. Everything
  here is in the saga, the execution consumer and the domain services.
- [x] **II. Curated tool boundaries.** Unaffected: no tool and no schema change.
- [x] **III. Approval-gated side effects.** Strengthened.
  - A mutation still happens only after a human approval.
  - A repeat can no longer apply it twice, and a reversal can no longer apply a change nobody
    approved (research.md D3).
  - The new outcome's notification is published only from `HandleExecutionCompletedAsync`, which
    runs only after a human `Approve`, so feature 010's reading holds: every notification follows
    a human decision.
- [x] **IV. Message-driven service integration.** Strengthened.
  - Mutations still arrive over AMQP from the saga.
  - "Dead-letter handling MUST be configured on all saga-to-service queues"
    (`constitution.md:62-63`) is met again: since feature 028, a failed message could not reach its
    `_error` queue. The read grant restores it.
  - Delivery guarantees and the retry policy are unchanged.
- [x] **V. Domain pluggability.** This sits inside **open tension 5**, as the spec's Assumption
  says.
  - These additions are e-commerce-bound and add to the domain-bound surfaces that tension 5
    lists (research.md D14):
    - the new outcome value and the five reasons, in Contracts;
    - the two optional message fields;
    - the saga's two new columns.
  - They sit where order-specific code already is. The core's wiring gains no domain line: nothing
    is added to `AppHost.cs`, to AgentHost's wiring, or to the orchestrator's `Program.cs`. The
    meter is registered from `AddOrderActionSaga`; if that proves impossible, `Program.cs` gains
    one line.
  - The ledgers live in the domain services, outside the core.
  - `PublishFaults = false` and the read grant name no message type.
  - The Docs stream adds one clause to tension 5 recording these additions, as 028 did for its
    declaration. Tension 5 is not resolved: that is a governance decision outside this feature.
- [x] **VI. Observability first.**
  - Each `RequiresReconciliation` outcome produces an `Error` log and a counter.
  - The domain services log replays, key conflicts and refused reversals.
  - No new service is added, and health checks are unchanged.

**Tech Stack.** No new technology. The deferred expiry is what would need a scheduler.

**Development Workflow.** Branch `030-mutation-leg-integrity` was created with
`/speckit-git-feature`.

**Post-design re-check (after Phase 1):** all six gates still pass. The design adds:
- two in-memory ledgers in domain services;
- one enum value and two optional message fields;
- two nullable columns and their migration;
- one meter;
- one read right per endpoint owner;
- one endpoint setting in the orchestrator.

Nothing crosses a boundary in a new direction.

## Project Structure

### Documentation (this feature)

```text
specs/030-mutation-leg-integrity/
├── spec.md
├── plan.md                 # this file
├── research.md             # decisions and evidence, from the spike030 design spike
├── data-model.md           # ledger records, outcomes and reasons, saga columns, leg classification
├── quickstart.md           # setup, test map, live drill
├── contracts/
│   ├── leg-idempotency.md        # repeats, conflicts, reversal by reference (order and inventory)
│   ├── outcomes-and-signal.md    # outcome values, descriptions, approval/notification, log, metric, runbook queries
│   └── failed-messages.md        # read grant, PublishFaults, what the broker shows
├── checklists/requirements.md
└── tasks.md                # /speckit-tasks
```

### Source code (repository root)

```text
NexusOps.Contracts/Dtos/OrderAction.cs                      # OrderActionExecutionOutcome: explicit values, + RequiresReconciliation = 3
NexusOps.Contracts/Messages/CompensateOrderMutationMessages.cs   # OrderMutationCompensated + string? FailureReason = null
NexusOps.Contracts/Messages/OrderActionExecutionCompleted.cs     # + string? ReconciliationReason = null
NexusOps.Contracts/Messages/NotificationRequested.cs        # doc comment: the outcome strings
NexusOps.Contracts/Dtos/ReconciliationReasons.cs            # NEW: the five reason strings, and All
NexusOps.OrderService/Data/OrderMutationOverlay.cs          # ledger, one lock, Execute(...) and Compensate(...)
NexusOps.OrderService/Data/OrderMutationRecord.cs           # NEW: what a decided leg recorded
NexusOps.OrderService/Consumers/ExecuteOrderMutationConsumer.cs   # → overlay.Execute; logs
NexusOps.OrderService/Consumers/CompensateOrderMutationConsumer.cs # → overlay.Compensate; logs
NexusOps.InventoryService/Data/InventoryMutationOverlay.cs  # Restock(...) under one lock, record with lines
NexusOps.InventoryService/Consumers/ExecuteInventoryRestockConsumer.cs # → overlay.Restock; logs
NexusOps.WorkflowOrchestrator/OrderAction/OrderActionExecutionConsumer.cs  # leg classification, outcome mapping, reason
NexusOps.WorkflowOrchestrator/OrderAction/OrderActionMetrics.cs           # NEW: meter NexusOps.WorkflowOrchestrator.OrderAction
NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs  # store detail + reason, signal, duplicate completion, AlreadyDecided detail
NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSagaState.cs  # ExecutionDetail, ReconciliationReason
NexusOps.WorkflowOrchestrator/OrderAction/OrderActionDbContext.cs  # column mapping, if needed
NexusOps.WorkflowOrchestrator/OrderAction/Migrations/<ts>_AddExecutionDetailAndReconciliationReason.cs  # NEW
NexusOps.WorkflowOrchestrator/OrderAction/ServiceCollectionExtensions.cs  # register OrderActionMetrics + AddMeter
NexusOps.WorkflowOrchestrator/Messaging/WorkflowOrchestratorBus.cs  # PublishFaults = false: callback + both manual endpoints
NexusOps.Messaging/BusTopology/RightsGenerator.cs           # read on own _error/_skipped
NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs           # WithDescription names the new outcome
NexusOps.Tests/Orders/…, Inventory/…, WorkflowOrchestrator/…, Bus/…, AgentHost/…   # see quickstart.md §2
NexusOps.Tests/Bus/Snapshots/rabbitmq-rights.txt            # reviewed snapshot change: + read on own _error/_skipped
NexusOps.IntegrationTests/MutationLegIntegrityTests.cs      # NEW
README.md, CLAUDE.md                                        # outcomes, signal, runbook (Docs stream)
```

**Structure decision.** No new project. Each change stays in the project that owns the behaviour:
- the ledgers stay beside the overlays they describe;
- the outcome mapping stays in the execution consumer;
- the outcome's storage and its signal stay in the saga, the one place an outcome becomes durable;
- the rights change stays in the generic generator.

## Design notes

- **Where the signal fires.** The saga logs and counts a `RequiresReconciliation` outcome when it
  records it, in `HandleExecutionCompletedAsync`.
  - The execution consumer is the wrong place: it runs again on every redelivery and retry, while
    the saga records only the first completion.
  - A saga retry after an optimistic-concurrency conflict can repeat the log, so the signal is
    at-least-once. The drill expects one, because nothing there conflicts.
- **How the executor classes a leg** ([data-model.md](data-model.md) §4).
  - An answer is confirmed. A fault is confirmed too, as today: it is the service's own report
    that the step failed. A domain consumer faults only before it applies anything, because if
    sending its answer throws, it logs the failure and returns without faulting (research.md D1).
    The executor then gets no answer, and classes the leg unconfirmed.
  - A timeout or any other transport exception is unconfirmed.
  - Cancellation of the consume itself (the host stopping) is rethrown, not classed. The message is
    redelivered, and the legs replay.
  - Change from today: a restock that fails with a transport exception, not a fault, was "confirmed"
    and triggered a reversal. It is now unconfirmed, and the order is not reverted, because the
    restock may have landed.
- **The completion carries the reason.** `OrderActionExecutionCompleted` gains an optional
  `ReconciliationReason`. It is an internal message (orchestrator to orchestrator), and an old
  sender simply omits it.
- **The stored description.**
  - The saga stores `Detail` in `ExecutionDetail`.
  - A later `AlreadyDecided` answer returns `Outcome: <value>. <stored detail>`, or today's
    `Outcome: <value>.` for rows from before the upgrade.
- **Rolling upgrade (FR-017, research.md D11).** Deploy in this order:
  1. the broker definitions with the read grant;
  2. the domain services;
  3. AgentHost;
  4. the orchestrator, which runs the migration at start.

  The read grant must be in place before any orchestrator runs with `PublishFaults = false`.
  Without it, `PublishFaults = false` alone turns the 22-second loop into a hot loop (E8, run A).

  | Mix | Behaviour |
  |---|---|
  | new domain services, old orchestrator | Replays are truthful; the old orchestrator ignores `FailureReason`. The old orchestrator's reporting faults (no `RequiresReconciliation`, an unread reversal result) remain until it is upgraded. |
  | old domain services, new orchestrator | No ledger: a replay is still refused ("already refunded"), and the old reversal always answers success. Nothing is worse than today, but nothing is fixed. Avoid. |
  | new orchestrator, old AgentHost | `/approve` shows the new outcome as the number `3`, since an unknown integer deserialises and `JsonStringEnumConverter` writes it bare. Avoid. |
  | old and new orchestrator instances | An old instance's completion has no reason, and never says `RequiresReconciliation`. The migration only adds nullable columns, which old instances ignore. |

  An action that is executing at the upgrade is redelivered to the new orchestrator. If the domain
  services kept their memory, the legs replay. If they restarted, the order is back at its seed
  state in the same restart (ACC-1), and the leg applies again. Either way the outcome is true.
- **What stays.**
  - Leg timeouts (5 s), retries and the approval timeout (25 s).
  - Two pending actions on one order (Assumptions).
  - `RevertToStatus` keeps its place in the message.
  - The domain consumers still check no sender: the broker does (028).
- **Poisoned messages for the tests and the drill (F0).** The real-bus test and the drill need
  messages that fail outright, deterministically, through the real services. The spike proved
  the fix with a consumer it made throw. The candidates, to be confirmed on a scratch broker under
  the generated rights plus the read grant:
  1. an `OrderActionExecutionCompleted` for an action awaiting approval. This is an event on the
     saga endpoint; the saga refuses it in that state;
  2. an `ApproveOrderAction` with no decider. This is a request on the saga endpoint, where
     `HandleApproveAsync` throws;
  3. an undeserialisable `BeginOrderActionExecution`. This is an event on the execution endpoint;
     F0 checks whether MassTransit publishes `ReceiveFault` for it, and whether `PublishFaults`
     suppresses it.

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on | Lane (model, effort) |
|---|---|---|---|
| F0. Verify the poisons | On the spike's scratch broker, with the generated definitions plus the read grant and `PublishFaults = false`: which of the three candidates is set aside cleanly, with no `access_refused`, while a healthy message runs once. Picks the integration test's and the drill's injections. | none | `spike030`: claude Opus 5.5, high |
| Foundation | Contracts: the enum value with explicit numbers, `ReconciliationReasons`, `FailureReason`, `ReconciliationReason`, the `NotificationRequested` comment; contract round-trip tests (an old shape deserialises, value `3` round-trips) | none | orchestrator, or a Sonnet lane at low |
| A. Order ledger [P] | `OrderMutationRecord`; `OrderMutationOverlay.Execute` and `.Compensate` under one lock; both consumers, with the failed-reply rule; logs; ledger, reversal-table and concurrency tests | Foundation | claude Sonnet 5.5, high |
| B. Restock [P] | `InventoryMutationOverlay.Restock` under one lock, with the lines check; consumer, with the failed-reply rule; logs; tests | none | claude Sonnet 5.5, medium |
| C. Outcomes and saga [P] | leg classification and outcome mapping; `OrderActionMetrics` and its registration; saga storage, signal, duplicate completion and `AlreadyDecided` detail; state columns, the migration; `WithDescription`; tests | Foundation | claude Sonnet 5.5, high |
| D. Failed messages [P] | the generator's read grant, the snapshot and rights tests; `PublishFaults = false` on the callback and both manual endpoints; an offline check that the callback is registered and sets it | none | claude Sonnet 5.5, medium |
| E. Integration tests | `MutationLegIntegrityTests` (FR-019's four cases); the whole suite with a hang bound | A–D integrated, F0 | claude Sonnet 5.5, high |
| Docs | README.md (OrderActionSaga: outcomes, the runbook and its two queries); CLAUDE.md (troubleshooting, Current Build State at the end, one clause in tension 5); the post-merge register text, drafted for the user | A–D | claude Sonnet 5.5, medium |
| Live drill | **before** on master `418c036`, at any time, on the same volumes; **after** once A–E are integrated | A–E, F0 | orchestrator, with a drill pane |

After Foundation, the lanes A, B, C and D touch disjoint files. A is order-service, B is
inventory-service, C is `WorkflowOrchestrator/OrderAction/` and `ApprovalEndpoints.cs`, and D is the
generator and `WorkflowOrchestratorBus.cs`. Each runs in its own worktree from the Foundation
commit. The orchestrator integrates them in the order D, B, A, C, and runs CI's dotnet job between
each.

## Complexity Tracking

No constitution gate is violated. Two additions are recorded for visibility, not as violations:

| Addition | Why needed | Simpler alternative rejected because |
|---|---|---|
| Migration adding `ExecutionDetail` and `ReconciliationReason` | FR-012 lists each reconciliation item *with its reason* from the durable record. FR-010 wants a later "already decided" answer to say what is known. The row stores neither today | Putting the reason only in the log fails FR-012. Encoding it in `PriorStatus` or the outcome name breaks existing readers |
| A read right on each owner's own `_error`/`_skipped` | MassTransit binds `<endpoint>_error` to its exchange, which RabbitMQ allows only with read on the source exchange. Without it no failed message is set aside (V1, run A) | Granting configure and write on MassTransit's `Fault--` exchanges instead leaves the bind refused (run E), and adds rights for events nothing consumes |
