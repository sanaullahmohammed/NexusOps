# Data Model: Approval Lifecycle

**Input**: [spec.md](spec.md) (FR-001 to FR-036) and [research.md](research.md) (D1 to D18).

The new durable data is two nullable columns and one index on the existing saga table, and one new value
of its state column.

## 1. Saga state: `OrderActionSagaState` (PostgreSQL)

**New nullable columns** (migration `AddApprovalDeadlineAndRejectionReason`, no default and no backfill):

| Column | Type | Written when | Meaning |
|---|---|---|---|
| `ApprovalExpiresAt` | `timestamptz NULL` | the action starts waiting for approval; for an action from before the upgrade, when it expires | the action's deadline (§3) |
| `RejectionReason` | `text NULL` | the rejection that takes effect carries a reason that is not blank | the approver's reason, word for word |

**New index:** (`CurrentState`, `RequestedAt`). The sweep (the periodic check for overdue actions, D1)
and the list read the open states only, and ended actions are never deleted.

**Existing columns this feature uses:**

| Column | Use |
|---|---|
| `CurrentState` (text) | gains the value `Expired` |
| `RequestedAt` | the start of the validation limit, and of the approval window for an action without a stored deadline |
| `DecidedAt` | the start of the execution limit. It stays null when an action expires |
| `CompletedAt` | when the action ended, however it ended. A correction (§4) moves it |
| `ExecutionOutcome`, `ExecutionDetail`, `ReconciliationReason` | written when the execution limit ends an action, and replaced once by a correction |
| `RequestResponseAddress`, `ApprovalResponseAddress` | cleared when a limit ends an action, because nobody is waiting any more |

**Rows from before the upgrade** keep null in both new columns. Everything below works for them.

## 2. States

```text
Validating ──▶ AwaitingApproval ──▶ Executing ──▶ Completed   Executed
     │              │      │             └──────▶ Failed      Failed | FailedAndCompensated | RequiresReconciliation
     │              │      └──▶ Rejected                         │
     │              └──▶ Expired  (new)                          └──▶ corrected once (new), if the reason is
     │                                                                execution_unconfirmed: Completed or Failed
     └──▶ Failed   no outcome: the order was not found, could not be read,
                   or the validation limit passed (new)
```

| How an action ended | `CurrentState` | `ExecutionOutcome` | `ReconciliationReason` | Decider | Notification |
|---|---|---|---|---|---|
| nobody decided in time (new) | `Expired` | null | null | none | `Expired` |
| the execution never reported back (new) | `Failed` | `RequiresReconciliation` | `execution_unconfirmed` | recorded | `RequiresReconciliation` |
| the validation never reported back (new) | `Failed` | null | null | none | none |
| every other way | as today | as today | as today | as today | as today |

What each message does in each state is in
[contracts/deadlines-and-outcomes.md](contracts/deadlines-and-outcomes.md).

## 3. Deadlines: `OrderActionDeadlines` (new, in memory)

One singleton in the orchestrator, and the only place that computes a deadline (D2). It holds the
settings, the clock and the time the orchestrator started.

| State | Deadline |
|---|---|
| `Validating` | `RequestedAt` + `ValidationTimeoutSeconds` |
| `AwaitingApproval` | `ApprovalExpiresAt`, or `RequestedAt` + `ApprovalWindowMinutes` if none is stored |
| `Executing` | the later of `DecidedAt` and the orchestrator's start, + `ExecutionTimeoutSeconds` |
| any ended state | none |

**Rules:**
- An action is overdue when the clock has reached its deadline (`now >= deadline`).
- The list shows an action only while `deadline > now`.
- A stored deadline never moves. A missing one follows the current setting until the action expires,
  and is stored then.
- `DecidedAt` is always set in `Executing`. If it were missing, `RequestedAt` would count.
- With two orchestrators, the one that handles the message applies its own start time. An action can
  then end one or more checks later, never earlier.

## 4. The correction (D6)

An action whose `ReconciliationReason` is `execution_unconfirmed` accepts one
`OrderActionExecutionCompleted`:

| Field | New value |
|---|---|
| `ExecutionOutcome`, `ExecutionDetail`, `ReconciliationReason`, `PriorStatus` | the message's |
| `CompletedAt` | now |
| `CurrentState` | `Completed` if the outcome is `Executed`, otherwise it stays `Failed` |

The reason is then no longer `execution_unconfirmed`, so the next completion is ignored, as in every
other ended action.

## 5. Settings: `OrderActionLifecycleOptions` (new)

Section `OrderAction`: `ApprovalWindowMinutes`, `ExecutionTimeoutSeconds`, `ValidationTimeoutSeconds`,
`SweepIntervalSeconds`. Values, ranges and defaults are in
[contracts/settings-and-signals.md](contracts/settings-and-signals.md).

## 6. Contract changes in `NexusOps.Contracts` (all additive)

| Type | Change | Read by |
|---|---|---|
| `OrderActionDecisionOutcome` (`Dtos/OrderAction.cs`) | `+ Expired = 6` | AgentHost (HTTP string) |
| `ReconciliationReasons` (`Dtos/`) | `+ ExecutionUnconfirmed = "execution_unconfirmed"`, also in `All` (now six) | saga, tests |
| `PendingOrderAction` (`Dtos/`, new) | one item of the list (§7) | AgentHost (HTTP body) |
| `CannotApproveReasons` (`Dtos/`, new) | `own_request`, `requester_unknown` | saga, list consumer, tests |
| `OrderActionOverdue(Guid CorrelationId)` (`Messages/`, new) | the sweep's message to the saga | saga |
| `ListPendingOrderActions(CallerIdentity Caller)` (`Messages/`, new) | the list's request | list consumer |
| `PendingOrderActionList(IReadOnlyList<PendingOrderAction> Items, int TotalPending)` (`Messages/`, new) | the list's answer | AgentHost |
| `NotificationRequested` | doc comment only: `Outcome` may be `Expired` | notification-service, unchanged |

`OrderActionExecutionOutcome` does not change: an expired action was never executed, so it has no
execution outcome.

## 7. Pending item: `PendingOrderAction`

Made for one caller, and never stored.

| Field | Type | From |
|---|---|---|
| `ApprovalReference` | `Guid` | `CorrelationId` |
| `ActionType` | `OrderActionType` | the row |
| `OrderId` | `string` | the row |
| `Amount` | `decimal?` | the row; null for a cancellation |
| `RequestedByName` | `string?` | the requester's display name; null if none is recorded |
| `Reason` | `string?` | the reason the request gave |
| `RequestedAt` | `DateTimeOffset` | the row |
| `ExpiresAt` | `DateTimeOffset` | the deadline (§3) |
| `CannotApprove` | `string?` | null if the caller can approve it; otherwise `own_request` or `requester_unknown` |

The requester's issuer and subject never leave the orchestrator (FR-020).

## 8. Signals

Six log events, one counter and two gauges:
[contracts/settings-and-signals.md](contracts/settings-and-signals.md). Feature 030's
`order_action.reconciliation_required` log and counter also cover the new reason.
