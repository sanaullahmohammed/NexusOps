# Contract: Outcomes, Descriptions and the Operator Signal

How an approved action's outcome is reported, where it appears, and what tells an operator to act
(research.md D4 to D7, D10 and D12; spec FR-009 to FR-012 and FR-021).

## Outcome values

| Value | Number on the bus | Meaning | Saga state |
|---|---|---|---|
| `Executed` | 0 | every leg confirmed | `Completed` |
| `Failed` | 1 | a service confirmed it changed nothing | `Failed` |
| `FailedAndCompensated` | 2 | the order changed, the stock release failed (confirmed), and the reversal was confirmed | `Failed` |
| `RequiresReconciliation` | 3 (new) | a change was made, or may have been, and the workflow could not confirm that it was completed or reverted | `Failed` |

The outcome appears in four forms:
- an integer on the bus;
- its name as text in `ExecutionOutcome`;
- its name as a string in `/approve`'s JSON (`JsonStringEnumConverter`);
- its name in `NotificationRequested.Outcome`.

## Reasons

| Reason | When |
|---|---|
| `order_unconfirmed` | the order change got no answer in time, or its send failed |
| `restock_unconfirmed` | the order change succeeded; the stock release got no answer in time, or its send failed |
| `compensation_refused` | the reversal answered `Success: false` (leg-idempotency.md, rows 2 to 7) |
| `compensation_failed` | the reversal faulted |
| `compensation_unconfirmed` | the reversal got no answer in time, or its send failed |

## Descriptions (`Detail`)

Each description says which legs were confirmed, which failed and which are unconfirmed. None claims
a change or a reversal that was not confirmed (FR-010). In these texts, `{id}` is the order id,
`{why}` is the leg's failure text, such as "the order service did not answer in time", and
`{reason}` is the service's `FailureReason`.

| Outcome (reason) | Text |
|---|---|
| `Executed`, refund | `Refund for order {id} executed.` (unchanged) |
| `Executed`, cancellation | `Cancellation for order {id} executed; inventory released.` (unchanged) |
| `Failed`, refused | the order service's `FailureReason` (unchanged) |
| `Failed`, fault | `The order service reported a failure for order {id}; nothing was changed.` |
| `FailedAndCompensated` | `Cancellation for order {id} could not complete: the stock release failed ({reason}). The order was reverted (confirmed).` |
| `order_unconfirmed` | `{Refund or Cancellation} for order {id}: the order change was sent but not confirmed ({why}), so it may have been applied. No stock was released. Check the order before acting.` (A refund omits the sentence about stock.) |
| `restock_unconfirmed` | `Cancellation for order {id}: the order was cancelled (confirmed). The stock release was not confirmed ({why}) and may still land. The order was not reverted.` |
| `compensation_refused` | `Cancellation for order {id}: the order was cancelled (confirmed) and the stock release failed ({reason}). The reversal was refused: {FailureReason}. The order is still cancelled.` |
| `compensation_failed` | `Cancellation for order {id}: the order was cancelled (confirmed) and the stock release failed ({reason}). The reversal failed. The order is still cancelled.` |
| `compensation_unconfirmed` | `Cancellation for order {id}: the order was cancelled (confirmed) and the stock release failed ({reason}). The reversal was not confirmed ({why}); the order may or may not have been reverted.` |

## Where the outcome appears (FR-010)

| Place | Shape |
|---|---|
| `/approve` | `200` with `OrderActionDecisionResult` as JSON: `{"approvalReference": "…", "decisionStatus": "Approved", "executionOutcome": "RequiresReconciliation", "message": "<Detail>"}`. This is the same status as `Failed` and `FailedAndCompensated`, because the decision was applied. `WithDescription` lists the new value. |
| saga row | `CurrentState = 'Failed'`, `ExecutionOutcome = 'RequiresReconciliation'`, `ReconciliationReason`, `ExecutionDetail` |
| a later `/approve` or `/reject` | `200`, `decisionStatus: "AlreadyDecided"`, the same `executionOutcome`, and `message`: `This action has already been decided. Outcome: RequiresReconciliation. <ExecutionDetail>`. The stored detail is appended for every outcome, not only this one (T028, "when a detail is stored"). A row from before the upgrade keeps `… Outcome: <value>.` |
| notification | notification-service logs `notification.logged` with `outcome: "RequiresReconciliation"` and `message: <Detail>`, with no change to its code |

## The signal (FR-011)

- **When.** The saga records a `RequiresReconciliation` outcome in `HandleExecutionCompletedAsync`.
- **Log.** `order_action.reconciliation_required` at `Error`, with `{Reference}`, `{OrderId}`,
  `{ActionType}` and `{Reason}`.
- **Metric.**
  - meter `NexusOps.WorkflowOrchestrator.OrderAction`;
  - counter `nexusops.order_action.reconciliation_required`, unit `{action}`;
  - tags `action_type` (`refund` or `cancellation`) and `reason`. A completion that carries no reason (an older orchestrator's) is logged and counted with `reason` `unknown`.

  There is no reference tag: it would make one series per action. An alert leads to the log and to
  runbook query 1.
- **At-least-once.** Both are emitted once per recorded outcome. A saga retry after a concurrency
  conflict can repeat them.
- **Privacy.** Neither carries a requester, a decider, a name, a subject or a token (SC-008).
- **Export.** The metric is exported over OTLP when Aspire sets `OTEL_EXPORTER_OTLP_ENDPOINT`. It
  shows on the dashboard under Metrics → `workflow-orchestrator`.

## A repeated completion (FR-013)

In `Completed` and `Failed`, a later `OrderActionExecutionCompleted` changes nothing. The saga logs
`order_action.completion_ignored` with `{Reference}`, `{RecordedOutcome}` and `{ArrivingOutcome}`:
- at `Information` when the outcomes match;
- at `Warning` when they differ. For example, a later run found that a release which had timed out
  had landed after all. The recorded outcome stands, and the warning tells the operator.

## Runbook (FR-012, FR-021)

The runbook goes in README.md (the `OrderActionSaga` section) and in CLAUDE.md (Configuration,
Troubleshooting). It queries database `workfloworchestrator`, table `"OrderActionSagaState"`:

```sql
-- 1. Actions that need reconciliation, with their reason
SELECT "CorrelationId", "OrderId", "ActionType", "ReconciliationReason", "ExecutionDetail", "CompletedAt"
FROM "OrderActionSagaState"
WHERE "ExecutionOutcome" = 'RequiresReconciliation'
ORDER BY "CompletedAt";

-- 2. Actions executing for more than two minutes (the legs' worst case is 15 s)
SELECT "CorrelationId", "OrderId", "ActionType", "DecidedAt"
FROM "OrderActionSagaState"
WHERE "CurrentState" = 'Executing' AND "DecidedAt" < now() - interval '2 minutes'
ORDER BY "DecidedAt";
```

| Reason | Check | Reconcile by hand |
|---|---|---|
| `order_unconfirmed` | `GET /orders/{id}`: is it refunded or cancelled? | If it changed and is a cancellation, check `GET /inventory/{sku}` for each line and release the stock. If it did not change, nothing was applied: the requester asks again. |
| `restock_unconfirmed` | `GET /inventory/{sku}` for each line: was it released? | If not, release it, or revert the order. |
| `compensation_refused`, `compensation_failed`, `compensation_unconfirmed` | `GET /orders/{id}` (is it still cancelled?) and the stock | Revert the order, or release the stock, so that the two agree. |
| query 2 (stuck `Executing`) | the orchestrator's `OrderActionExecution_error` queue and log, then the order and the stock | as above; the row stays `Executing` until the expiry exists (a new register entry, with REL-3) |

- After a domain-service restart, the orders are back at their seed state and the ledgers are empty
  (ACC-1). The runbook says so.
- There is no endpoint, and no way to mark an item resolved inside the system (Clarifications).
