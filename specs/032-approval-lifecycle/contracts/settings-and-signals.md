# Contract: Settings, Signals and the Runbook

The orchestrator's settings for deadlines, what it logs and measures, and what an operator does with it
(research.md D5, D7, D10 and D11; spec FR-011, FR-025 to FR-029 and FR-036).

## Settings: section `OrderAction` (workflow-orchestrator)

All are optional whole numbers. Env form: `OrderAction__<Key>`.

| Key | Default | Valid | Meaning |
|---|---|---|---|
| `ApprovalWindowMinutes` | `1440` (24 h) | 1 to 43200 (30 days) | how long an action may wait for a decision. A change applies to actions that start waiting after it |
| `ExecutionTimeoutSeconds` | `120` | 30 to 3600 | how long an approved action may go without reporting back. The smallest value is above `/approve`'s 25 s; the default is above the longest execution, about 76 s |
| `ValidationTimeoutSeconds` | `30` | 15 to 600 | the same for the validation of a request. The smallest value is above the 10 s a requester waits |
| `SweepIntervalSeconds` | `15` | 1 to 30 | how often deadlines are checked |

They are read and checked at start. A value outside its range, or not a whole number, stops the
orchestrator. For a value outside its range, the error names every such key and does not repeat the
value, for example `OrderAction:SweepIntervalSeconds must be between 1 and 30.`

## Log events

| Event | Level | Fields | When |
|---|---|---|---|
| `order_action.expired` | Information | `Reference`, `ActionType`, `By` (`sweep` or `gate`) | an action expires |
| `order_action.validation_expired` | Warning | `Reference`, `ActionType` | the validation limit ends an action |
| `order_action.validation_ignored` | Information | `Reference`, `State` | a validation result arrives too late |
| `order_action.outcome_corrected` | Warning | `Reference`, `RecordedOutcome`, `ArrivingOutcome` | a late real result replaces an unconfirmed record |
| `order_action.sweep_failed` | Warning | `ExceptionType` | a check of the deadlines did not finish. The next one starts again |
| `order_action.sweep` | Debug | `Due` | a check found overdue actions |

- The execution limit has no event of its own: feature 030's `order_action.reconciliation_required`
  (`Error`) covers it, with the reason `execution_unconfirmed`.
- `sweep_failed` carries the exception's type only. Its message can hold a host name or a query.
- No event carries a requester, a decider, a token or either kind of reason text (FR-029).

## Metrics

On the existing meter `NexusOps.WorkflowOrchestrator.OrderAction`:

| Instrument | Kind, unit | Tags | Meaning |
|---|---|---|---|
| `nexusops.order_action.expired` | counter, `{action}` | `action_type` (`refund`, `cancellation`) | actions that expired. At least once, like the logs |
| `nexusops.order_action.pending` | gauge, `{action}` | none | actions that wait for a decision and can still get one |
| `nexusops.order_action.pending.oldest_age` | gauge, `s` | none | how long the oldest of them has waited since its request; `0` if none waits |
| `nexusops.order_action.reconciliation_required` | counter, unchanged | gains the `reason` value `execution_unconfirmed` | feature 030's signal |

- The gauges are refreshed at every check, so the count can be one interval old. The age keeps growing in
  between.
- Before the first check, and after one that could not read the database, the gauges report nothing. No
  value is not the same as `0`.
- With more than one orchestrator, each reports the whole queue. Take the maximum, not the sum.

## The runbook (README.md and CLAUDE.md)

**Query 1** (actions that need reconciliation) is unchanged, and lists the new reason too. Its table gains
a row:

| Reason | When | Check | Reconcile by hand |
|---|---|---|---|
| `execution_unconfirmed` | The execution did not report back within its limit. | Run query 1 again: a late result may have corrected the record. If the reason is still this one, look at the orchestrator's `OrderActionExecution` queue. While it holds a message, the execution can still run, so wait. Then `GET /orders/{id}` and, for a cancellation, `GET /inventory/{sku}` for each line. | If nothing changed, the requester asks again. If only part of a cancellation was made, release the stock or revert the order. |

- **After reconciling by hand, do not move the action's message back from `OrderActionExecution_error`.**
  The order step would answer from its record, and the stock would be released a second time.
- An action requested again while the first execution is still to come is safe: only one of the two can
  change the order (feature 030), and each records what happened to it. The exception is a restart of
  order-service in between, which forgets both (ACC-1).
- The counter does not go down after a correction. The log `order_action.outcome_corrected` names the
  action.

**Query 2** (still executing) allows for the limit plus a minute:

```sql
-- 2. Actions still executing one minute after the limit (120 s by default)
SELECT "CorrelationId", "OrderId", "ActionType", "DecidedAt"
FROM "OrderActionSagaState"
WHERE "CurrentState" = 'Executing' AND "DecidedAt" < now() - interval '3 minutes'
ORDER BY "DecidedAt";
```

It should be empty. A row in it no longer means a lost execution. It means that the deadlines are not
being checked, or that the limit has started again:
- `order_action.sweep_failed` in the orchestrator's log: the database or the bus is unavailable;
- the orchestrator keeps restarting. Each start gives an executing action the full limit again, so fix the
  restarts;
- it started less than the limit ago, or a longer limit is configured.

**A growing queue.** `nexusops.order_action.pending.oldest_age` near the approval window means that
requests are about to expire undecided. An approver finds them with `GET /api/approvals?status=pending`.
