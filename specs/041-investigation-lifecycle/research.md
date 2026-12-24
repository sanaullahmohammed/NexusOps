# Research: Investigation Lifecycle and Old Records

**Source.** The code at `8881212`, and trials on 2026-12-24 with a temporary `postgres:18.3` container. The trial program ran the
unchanged orchestrator code (both sagas, their Entity Framework repositories and outboxes) on MassTransit's in-memory transport. The scripts
are in `NexusOps.worktrees/_handoff/041-plan-checks/`. The container is removed.

**How each fact is marked.**
- **[run]**: seen in a trial, with its name.
- **[code]**: read from the code.
- **[design]**: a decision not exercised yet.

## Current state [code]

| Point | Today |
|---|---|
| an investigation whose report is lost | stays `Investigating`; no message or check ends it |
| the investigation's log | only `bus.reply_dropped` |
| ended rows of both sagas | never deleted, never changed by age |
| an action that failed at validation with an answer | has no `CompletedAt` |
| a reconciled action | nothing distinguishes it from an open one; runbook query 1 always lists it |
| a decision on an ended action | the answer uses the state, the outcome, the description and `ApprovalExpiresAt`, never a name or a reason |

## D1. The clean-up reads references first, then repeats every condition on the change *(FR-010, FR-013, FR-014)*

**Decision.** One portion is two statements: read up to 1,000 references of due rows, then change the rows with these references **that are
still due**. Both use the same expression.

**Evidence [run] S1.** A late result held a row, uncommitted, while the clean-up arrived. The row was due before the correction, and not after it.

| How the clean-up is written | Personal data after the correction |
|---|---|
| one `UPDATE`, with the conditions only in an inner `SELECT … LIMIT` | **removed: wrong** |
| the same, with `FOR UPDATE SKIP LOCKED` in the inner `SELECT` | kept |
| references first, conditions repeated on the `UPDATE` | kept |

In the first form, PostgreSQL waits for the row and then does not check the inner conditions again. Entity Framework writes the same kind of
statement for `Take(n)` followed by `ExecuteUpdate`, and it removed the data too **[run] S8**. So the shortest code is the wrong one.

**Evidence [run] S2.** 400 late results met two clean-ups at once, five times. Every time all 400 corrections were recorded, no row was half cleaned,
and none was cleaned after its correction. When the clean-up came first, the saga's save was refused (`40001`, "could not serialize access due to
concurrent update"), and the present message retry repeated it with success.

**Alternatives rejected.**
- *`FOR UPDATE SKIP LOCKED`:* also right, but it needs SQL text, and a test could not run the same expression over a list, as
  `OrderActionQueries` allows.
- *One message per action, as for deadlines:* 100,000 messages for something that needs no decision by the saga. The check of the conditions in
  the statement is enough.

## D2. Portions of 1,000 *(FR-019, SC-006)*

**Evidence [run] S3.** 100,000 old actions, with four callers requesting and approving refunds all the time:

| Portion | Whole clean-up | Longest single change | Request: median / longest | Approval: median / longest |
|---|---|---|---|---|
| no clean-up | – | – | 52 / 190 ms | 51 / 126 ms |
| 500 | 3.7 s | 172 ms | 49 / 89 ms | 50 / 107 ms |
| 1,000 | 2.6 s | 42 ms | 46 / 97 ms | 46 / 100 ms |
| 5,000 | 1.9 s | 108 ms | 49 / 110 ms | 48 / 129 ms |
| 100,000 | 1.6 s | 1,451 ms | 47 / 157 ms | 44 / 87 ms |

No size slows a request or an approval. 1,000 keeps each statement far below the limit of 5 seconds per call (D5), also on a much slower
database. Deleting 100,000 old investigations (200 MB) took 3.2 s in portions of 1,000, with one portion of 1.5 s **[run] S5**.

When nothing is due, the hourly search reads the whole table: 24 ms with 300,000 rows **[run] S4**. So no index is added.

## D3. The previous version works on the upgraded database *(FR-025)*

**Evidence [run] S6.** The present code ran on a database with the two new columns and one more entry in the migration history:
- its start-up migration accepts the database;
- a refund was requested, approved and executed, also one that had waited during the clean-up;
- for each of the seven kinds of ended actions, approving and rejecting gave the same answers before and after the removal (SC-004). The kinds
  are: executed, failed, failed and compensated, requires reconciliation, failed at validation, rejected, expired.

Both new columns may be empty, so the old version's inserts still work. After going back, it stores names again, and the next upgrade
removes the old ones. This trial had no RabbitMQ; the live check repeats it with the real broker.

## D4. A stuck investigation is ended by the saga, as in feature 032 *(FR-001 to FR-003, FR-007, FR-008)*

**Decision.** A periodic check publishes a new internal message, `OrderInvestigationOverdue(CorrelationId)`, for each overdue investigation. The
saga compares the investigation's own start with the clock and decides. It marks each source that has not reported as `TimedOut` and then uses the
present rules for the completeness. It sends no answer: the caller's wait ended after 12 seconds.

**Why.** The saga's version check then makes exactly one of a report and the limit win, as proved for actions in feature 032. A direct
change in the database would need its own copy of the rules.

- The limit counts from `StartedAt` or the orchestrator's start, whichever is later (FR-002).
- The message lives for one minute. A lost one does no harm, because the next check finds the investigation again.
- The query needs no index: 34 ms with 100,000 ended rows, every 15 seconds **[run] S5**. The deletion keeps the table small. So the
  investigations need **no migration**.

## D5. One base class for the periodic checks *(FR-019 to FR-021)*

**Decision.** Feature 032's `OrderActionDeadlineSweep` holds what every such check needs: a first run at the start, a timer, a limit of 5 seconds for each
call, and care for a call that was given up. This part moves to a base class, `Hosting/PeriodicCheck.cs`, which names no domain concept
(Principle V). Four services use it: the present check, the check for investigations, and one clean-up for each saga.

**Why separate services.** A clean-up that fails or hangs must not delay a deadline (FR-021).

**Alternative rejected.** Copying the code three times. Its rules came from trials (032, P8) and are easy to get wrong. The 23 present tests of
the check stay unchanged and guard the move.

## D6. Two new columns for actions *(FR-011, FR-015 to FR-018)*

**Decision.** `PersonalDataRemovedAt` and `ReconciledAt`, both a time that may be empty.

- An empty requester with a `PersonalDataRemovedAt` was removed. Without it, the requester was never known (FR-011).
- `ReconciledAt` is written only by the command in README.md. The saga clears it when a late result corrects the record (FR-018).
- The retention time counts from `CompletedAt`, or else `DecidedAt`, or else `RequestedAt`; and for an action that needed reconciliation, from the note.
- A note counts only if it is not earlier than the recorded end. So a note that the previous version left behind after a late result does not hide the
  new outcome.

**Evidence [run] S7.** The command answered `UPDATE 1` for an open action, and `UPDATE 0` for one that was noted already and for one that needs no
reconciliation.

## D7. The log *(FR-004 to FR-006, FR-020)*

The events are in [contracts/settings-and-signals.md](contracts/settings-and-signals.md). An investigation's end is logged before the save, like
every event of feature 030 and 032. If a report and the limit meet in the same moment, the attempt that loses may already have written its line. The
record is always right. The spec's edge case says so.

**Alternative rejected.** Logging after the save. It needs a hook in the database layer that the in-memory tests would not see, for a case that needs
two events within milliseconds after 60 quiet seconds.

## D8. The race test *(FR-023, SC-008)*

**Decision.** Of the 100 approvals,
- 10 have a deadline 15 seconds after they are sent, so they win unless the system is more than 15 seconds slow;
- 5 are sent 3 seconds after their deadline, so they always expire, because the approval gate reads the clock itself;
- 85 stay as today, within half a second around their deadline.

Every other check stays, also that both sides must win. The test takes about 15 seconds longer.

**Alternative rejected.** Dropping the condition. Then a broken system in which every approval expires would pass.

## D9. What remains of the personal data

- **In the database**, PostgreSQL keeps the old version of a changed row until its own clean-up (autovacuum) has run. Backups keep it as long as they
  exist.
- **`OutboxMessage`** holds a notification, with a rejection's reason, only until it is sent. It was empty after the trials **[run]**.
- **Elsewhere:** the notification service's log, kept notifications, and failed messages in `_error` queues. README.md names these places.

## Open risks

- A shorter retention time takes effect at the next start and cannot be undone.
- The reconciliation command works directly on the database. Its conditions protect the record, but it needs database access.
- The trials used one machine with a fast disk. On a slow one, a portion that needs more than 5 seconds ends the clean-up until the next hour,
  with a warning in the log.
