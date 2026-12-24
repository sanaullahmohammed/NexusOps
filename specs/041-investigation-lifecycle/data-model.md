# Data Model: Investigation Lifecycle and Old Records

## 1. Action (`OrderActionSagaState`)

One migration, `AddReconciledAtAndPersonalDataRemovedAt`:

| New column | Type | Written by |
|---|---|---|
| `ReconciledAt` | `timestamp with time zone`, may be empty | the command in README.md; cleared by the saga when a late result corrects the record |
| `PersonalDataRemovedAt` | `timestamp with time zone`, may be empty | the clean-up, once |

**Personal data**, eight columns: `RequestedByIssuer`, `RequestedBySubject`, `RequestedByName`, `DecidedByIssuer`, `DecidedBySubject`,
`DecidedByName`, `Reason`, `RejectionReason`.

**Ended**: `Completed`, `Rejected`, `Expired`, `Failed`.

**Open for reconciliation**: `ExecutionOutcome = RequiresReconciliation`, and `ReconciledAt` is empty or earlier than `CompletedAt`. A note that is
older than the recorded end belongs to an earlier outcome (the previous version does not clear it).

**Due for the clean-up**, all of:
- `PersonalDataRemovedAt` is empty;
- the action has ended;
- `CompletedAt`, or else `DecidedAt`, or else `RequestedAt`, is at least the retention time ago;
- if the outcome is `RequiresReconciliation`: `ReconciledAt` is not earlier than that time, and is itself at least the retention time ago.

The clean-up empties the eight columns and sets `PersonalDataRemovedAt`, in one statement. It changes nothing else.

| Requester | `PersonalDataRemovedAt` | Meaning |
|---|---|---|
| present | empty | complete record |
| empty | empty | the requester was never known (before feature 025) |
| empty | a time | removed at that time |

## 2. Investigation (`OrderInvestigationSagaState`)

No new column and no migration.

| From | Event | To |
|---|---|---|
| `Investigating` | the last report | `Completed` or `Failed`, as today |
| `Investigating` | `OrderInvestigationOverdue`, limit reached | each source still `Pending` becomes `TimedOut`; then `Completed` (degraded) or `Failed` (no order) |
| `Investigating` | `OrderInvestigationOverdue`, limit not reached | unchanged |
| `Completed`, `Failed` | any report or `OrderInvestigationOverdue` | unchanged |
| deleted | any report or `OrderInvestigationOverdue` | ignored |

**Limit reached**: now is at least `TimeLimitSeconds` after `StartedAt` and after the orchestrator's start.

**Due for deletion**: the state is `Completed` or `Failed`, and `CompletedAt`, or else `StartedAt`, is at least the retention time ago.

## 3. Message

`OrderInvestigationOverdue(Guid CorrelationId)`: internal, published and consumed by `workflow-orchestrator` only.
