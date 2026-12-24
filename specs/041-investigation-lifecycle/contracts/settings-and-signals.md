# Contract: Settings, Log and Operator Commands

## Settings of the orchestrator

All are optional whole numbers. A value outside its range stops the start and names the key, not the value.

| Key | Default | Valid | Meaning |
|---|---|---|---|
| `OrderInvestigation:TimeLimitSeconds` | 60 | 30–3600 | how long an investigation may stay open |
| `OrderInvestigation:SweepIntervalSeconds` | 15 | 1–30 | how often this is checked |
| `OrderInvestigation:RetentionDays` | 7 | 1–3650 | when an ended investigation is deleted |
| `OrderInvestigation:CleanupIntervalSeconds` | 3600 | 1–3600 | how often old investigations are looked for |
| `OrderAction:RetentionDays` | 30 | 1–3650 | when an ended action loses its personal data |
| `OrderAction:CleanupIntervalSeconds` | 3600 | 1–3600 | how often old actions are looked for |

Env form: `OrderAction__RetentionDays`. Every check also runs once at the start.

## Log events

| Event | Level | Values |
|---|---|---|
| `order_investigation.started` | Information | reference, order |
| `order_investigation.ended` | Information if complete and ended by a report, otherwise Warning | reference, order, completeness, missing sources (`Order`, `Inventory`, `Product`, or `none`), duration in ms, ended by (`report` or `limit`) |
| `order_investigation.sweep_failed` | Warning | the exception's type |
| `order_investigation.deleted` | Information | number of rows |
| `order_investigation.cleanup_failed` | Warning | the exception's type |
| `order_action.personal_data_removed` | Information | number of rows |
| `order_action.cleanup_failed` | Warning | the exception's type |

No event holds a customer, a name, a reason, or the content of an order, stock or product. A clean-up that changed nothing logs nothing. One that failed
part way logs both the number and the failure.

## Operator commands (README.md, "When an action needs reconciliation")

Query 1 gets one more condition, `AND ("ReconciledAt" IS NULL OR "ReconciledAt" < "CompletedAt")`. After the check by hand:

```sql
-- 3. Note that an action was reconciled. "UPDATE 1" means noted. "UPDATE 0" means that it was not open for reconciliation.
UPDATE "OrderActionSagaState" SET "ReconciledAt" = now()
WHERE "CorrelationId" = '<reference>'
  AND "ExecutionOutcome" = 'RequiresReconciliation' AND ("ReconciledAt" IS NULL OR "ReconciledAt" < "CompletedAt")
RETURNING "CorrelationId", "OrderId", "ReconciliationReason";
```
