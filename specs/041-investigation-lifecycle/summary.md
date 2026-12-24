# Feature 041 summary: investigation lifecycle and old records

**Closes** ISSUES.md REL-15 (an investigation can stay open without a sign), QUA-12 (ended actions keep names and reasons forever) and QUA-15 (a
test that can fail only because the machine is slow). **Branch** `041-investigation-lifecycle`, on master `8881212`. **Date** 2026-12-24.

## What changed

- **An investigation always ends.** After 60 seconds, sources that have not reported count as timed out, and the usual rules decide.
- **The log says how it went:** one line at the start, one at the end with completeness, missing sources, duration and cause.
- **Old records.** 30 days after its end, an action loses names, technical identities and both reasons; the rest stays, and a late decision gets
  the same answer. An investigation is deleted after 7 days. Both times can be changed.
- **Reconciliation can be noted,** with a command in README.md. Until then the action stays complete, whatever its age.
- **The race test** has 15 approvals whose right end does not depend on the machine's speed.

## Live check: the real AppHost, the same volumes before and after

| Step | Before (`8881212`) | After |
|---|---|---|
| 1 three investigations: complete, inventory frozen, a report lost | the third still open after 90 s and until the upgrade; nothing in the log | the one from before ended 60 s after the start; a new one 60.6 s after its own. Three start lines and an end line for each end |
| 2 seven kinds of ended action, 31 and 29 days old | all 14 complete | at the first start, 6 of the 7 older ones were cleaned; the one open for reconciliation and the 7 younger ones are unchanged. Nothing else in a cleaned row changed |
| 3 a second decision on each | 14 answers noted | 14 of 14 the same |
| 4 investigations that ended 8 and 6 days ago | both there | the first deleted, the second there |
| 5 the action open for reconciliation | complete | listed by query 1; the README's command noted it once (`UPDATE 1`, then `UPDATE 0`; `UPDATE 0` for an executed action); off the list; still complete after two clean-ups; cleaned after its time |
| 6 an action that waited across the upgrade | waiting | approved and executed |
| 7 100,000 old actions, with refunds requested and approved meanwhile | – | cleaned in about 7 s. One request with its approval: median 135 ms, slowest 727 ms (without the clean-up 148 and 1,033 ms) |
| 8 the old version on the upgraded database and broker | – | starts, answers an investigation, executes a refund, and gives the same 14 answers |

The times were set in the database. One kind, `FailedAndCompensated`, was made there too, as a copy of the unconfirmed cancellation with another
outcome. The upgrade query of README.md counted what the clean-up would take. The broker refused nothing. The passwords of the five .NET services
and of the database were searched for in all output, and names and reasons in the orchestrator's log: found nowhere.

## Success criteria

| Criterion | Result |
|---|---|
| SC-001 to SC-005, SC-007, SC-009 | met, live |
| SC-006 | met, live: not slower at all, one second is allowed |
| SC-008 | met: 10 of 10, below |

## Each rule undone once (15 rules, 18 trials)

All were noticed by offline tests, without a database.

| Undone | Tests that fail (of 162) |
|---|---|
| the conditions repeated in the `UPDATE` | 1, and with a real database the held-record test |
| the conditions repeated in the `DELETE` | 1 |
| the exception for open reconciliations | 2 |
| the note's age; a note older than the end | 2; 2 |
| the note cleared by a correction | 4 |
| the later of both starts, in the saga; in the query | 2; 2 |
| `TimedOut` for missing sources | 8 |
| `PersonalDataRemovedAt` | 1 |
| each of the eight columns | 1 each |

## The race test ten times (SC-008)

| Machine | Passed | Of the 85 close approvals, in time | Slowest event late by |
|---|---|---|---|
| quiet | 5 of 5 | 40 each time | 15 to 62 ms |
| all 22 processors busy | 5 of 5 | 8, 8, 15, 15, 18 | 64 to 182 ms |

Under load the close ones moved to one side, as in the failure of feature 039. The 15 with a margin always ended as planned.

## Tests

- Offline: 1397 of 1397 (94 new). Integration: 41 of 41 (6 new).
- Beyond the plan: `RetentionSqlTests` reads the two statements that remove data without a database, because the integration tests run only on
  master. `BoundedReplyTests` and `EvaluationFixtureTests` needed one more registration; what they check did not change.

## What is not covered

- **Removed data does not come back.** The first start of the upgrade removes it. README.md says so before the steps.
- Backups, the log of notification-service, kept notifications and `_error` queues can still hold names or reasons.
- An action that needs reconciliation keeps its personal data until somebody notes it. The note says when, not who, and does not check the order.
- If two events meet, the end line can appear twice. The record is right.
- Two orchestrators cleaning at the same time were not run live. The statements repeat their conditions, so a second one finds nothing to change.
