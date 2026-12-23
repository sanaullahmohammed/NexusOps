# Quickstart: Approval Lifecycle

How to build and test this feature, which test covers which requirement, and the live drill that shows
the change before and after (spec FR-033 to FR-035).

## 1. Setup

- **Nothing has to be configured.** The four settings have defaults
  ([contracts/settings-and-signals.md](contracts/settings-and-signals.md)). There is no new secret. The
  migration `AddApprovalDeadlineAndRejectionReason` runs when the orchestrator starts, and the AppHost
  writes the new bus rights itself.
- **The first start expires old pending actions.** To keep them in a local database, set
  `OrderAction__ApprovalWindowMinutes` in the shell that starts the AppHost.
- **To see an expiry quickly**, set `OrderAction__ApprovalWindowMinutes=1` and
  `OrderAction__SweepIntervalSeconds=1`.
- **Offline tests:** `dotnet test NexusOps.deployable.slnf`, no credentials. Baseline at `c8a253c`: 635 of
  635.
- **Real bus:** `dotnet test NexusOps.IntegrationTests --blame-hang-timeout 10m`, with the HTTPS
  development certificate trusted through `SSL_CERT_DIR`, as in CI's `integration-tests` job. Feature 030
  recorded 30 of 30. Lanes run CI's dotnet job with `_handoff/lanes-common/ci-dotnet.sh <dir> <tag>`, and add
  `--it` for this suite.
- **package-lock.** Each AppHost or integration run rewrites `frontend/package-lock.json`. Restore it, and
  never commit it.

## 2. Test map

### Offline (`NexusOps.Tests`)

| Requirement | Test class | Asserts |
|---|---|---|
| FR-001, FR-007, FR-008, FR-014 | `WorkflowOrchestrator/OrderActionDeadlinesTests` (new) | for each open state, just before, at and after its deadline; a stored deadline against a missing one; a changed window moves only the missing one; a start after the approval gives the full limit again; no ended state is overdue |
| FR-002, FR-017, FR-018 | `WorkflowOrchestrator/OrderActionQueriesTests` (new) | the overdue, pending and backlog queries, run over a list, agree with the policy for every row; oldest first; the caps; each translates with `ToQueryString()`; the model has no change that the migration lacks |
| FR-001 to FR-006, FR-014, FR-026 | `WorkflowOrchestrator/OrderActionExpiryTests` (new) | an action that starts waiting gets its deadline stored; an overdue message before the deadline does nothing, and in every ended state does nothing; after it: the state, the columns, the exact text, one notification, the log and the counter; an approval and a rejection after the deadline, also by the requester and with no recorded requester; every later decision gets the same answer; the validation limit; a late validation result in every state |
| FR-008 to FR-010, FR-012, FR-013, FR-026 | `WorkflowOrchestrator/OrderActionExecutionLimitTests` (new) | the outcome, reason and exact description of both kinds of action; one error log and one count; no execution message and no reply; the later answer; a late result of each of the four outcomes, and a second one |
| FR-021, FR-023, FR-024 | `WorkflowOrchestrator/OrderActionRejectionReasonTests` (new) | stored word for word with line breaks and emoji; blank and missing give null; the notification with and without it; dropped for a decided and for an expired action |
| FR-002, FR-025, FR-027 | `WorkflowOrchestrator/OrderActionDeadlineSweepTests` (new) | a check at start and one per interval; one message per overdue action, living one hour; at most 500; the gauges, also while the bus is away; a failed or hanging read or publish ends the check at its bound, is logged with its type only, and the next check works; the host keeps running |
| FR-011, FR-028 | `WorkflowOrchestrator/OrderActionLifecycleOptionsValidationTests` (new) | the defaults; each key below and above its range, named and without its value; several at once; not a number; the smallest execution limit is above `AgentHostBus.ApproveTimeout`; the default is above the longest execution, computed from the leg timeout, three legs and the endpoint's retry intervals |
| FR-016 to FR-020 | `WorkflowOrchestrator/PendingOrderActionsConsumerTests` (new) | every field; the order; both reasons why a caller cannot approve, and that a different issuer is a different caller; 50, 51 and 60 waiting, and a queue that shrinks between the two reads; an action past its deadline is absent; an empty list; a request without a caller faults; the answer holds no issuer or subject |
| FR-015, FR-019 | `AgentHost/ApprovalListEndpointTests` (new) | the body, also when empty; `400` for a missing, empty, repeated or other status, with nothing sent; `401` and `403`; `504` and `503` with their texts; the caller comes from the token; no name or reason in a log |
| FR-015 | `Tools/AgentToolListTests` (new) | the agent has exactly its nine tools |
| FR-005, FR-022 | `AgentHost/ApprovalEndpointTests` (extended) | `Expired` passes through as `200` and does not log `approval.refused`; a reason of 500 characters is sent; 501, or a NUL, gives `400` and sends nothing |
| FR-031 | `Bus/` (extended) | the new rows; only `agent-host` can send the list request; the snapshot gains exactly the names in contracts/bus-and-upgrade.md; the registrations match; the new endpoint does not publish faults |
| FR-032 | `Contracts/OrderActionContractCompatibilityTests` (extended) | `Expired` is 6 and moves no other number; six reasons; a list item without its optional fields can be read |
| FR-030 | the existing tests of the saga, the endpoints and both workflows | unchanged results for every action decided in time |
| FR-029, SC-008 | all of the above that capture logs | no requester, decider, request reason or rejection reason in any log or tag |

**Changes to existing tests, all deliberate:**
- `BusDeclarationCoverageTests`: 25 message records become 28, 20 routes 22, and 4 response types 5.
- `HumanAuthorityRightsTests`: five human-authority types become six, in two tests and their names.
- The rights snapshot.
- The compatibility test that pins five reasons.
- The places that build the saga or its metrics by hand (`OrderActionSagaTests`, `OrderActionRepeatTests`,
  `BoundedReplyTests`) register the new policy and clock. Their assertions do not change.
- `ApprovalTestHost` gains a fake consumer for the list.

### Real bus (`NexusOps.IntegrationTests/ApprovalLifecycleTests`, new; push to master only)

The fixture starts the orchestrator with `OrderAction__SweepIntervalSeconds=1` and
`OrderAction__ExecutionTimeoutSeconds=30`, and gets a request client for the list. The tests read
notifications as `notification-service`, from that service's own queue: its rights allow no other, and the
fixture does not start the service. They pick out their own actions by reference. They move deadlines with
SQL, using their own clock and not the database's.

| FR-034 | Case | Asserts |
|---|---|---|
| 1 | an action expires | with its deadline moved into the past, it is `Expired` within seconds; one notification; the order is unchanged; a late approval gets `Expired` |
| 2 (SC-002) | 100 approvals that meet their deadline | on ORD-0009, whose refund is refused, so nothing changes. After a warm-up, the deadlines are spread over two seconds. Each approval is sent within half a second of its own deadline, before or after it, and an overdue message is sent at the deadline, as from a second orchestrator. For every action: one outcome, one notification, and an answer that agrees with the record. The test fails if either side never wins |
| 3 | an execution with no message left | an action set to `Executing` by SQL ends as `RequiresReconciliation` with `execution_unconfirmed`, one notification, and an unchanged order |
| 4 | the list | an own request, an action with no recorded requester (cleared by SQL) and another caller's action, each marked correctly and in order; the last is approved by the reference from the list |
| 5 | a rejection with a reason | in the record and in the notification, word for word |

Each case also checks that the broker logged no new `access_refused`. The other 30 tests run unchanged on
the same fixture.

## 3. Live drill (FR-035)

Run it on the real AppHost, on the **same data volumes** before and after:
- **before:** master `c8a253c`. The branch's code is the same until the implementation is integrated;
- **after:** the integrated `032-approval-lifecycle` branch.

Do the two halves within 24 hours of each other, so that step U's action is still inside its window.
Start the AppHost with `_handoff/025-drill/apphost.sh <tag>`, from the main checkout, because the volume
names depend on its path. Never read that pane as a whole: it prints the dashboard's login token.

### Tools and credentials

- **Helpers.** `_handoff/032-drill/lib032.sh`, on top of `030-drill/lib030.sh`, which provides `chat`,
  `decide`, `pending`, `newref`, `order`, `ready`, `pg`, `arow`, `one_pid`, `svclog` and `refusals`.
- **Caller tokens.** Only the user mints them, with `_handoff/025-drill/mint-tokens.sh`. alice and bob have
  both roles, carol only the chat role. The current ones expire at 2026-12-24 03:33 UTC. Scripts load them
  into variables and never print them.
- **Database.** `pg` runs `psql` in the Postgres container with the container's own password.
- **Metrics** are read on the dashboard by the user, under Metrics, `workflow-orchestrator`.

**To add in `lib032.sh`:**

```bash
ROWS='"OrderActionSagaState"'
states()   { pg "SELECT \"CurrentState\"||' '||count(*) FROM $ROWS GROUP BY \"CurrentState\" ORDER BY 1"; }
# move a waiting action's request 25 hours back
backdate() { pg "UPDATE $ROWS SET \"RequestedAt\"=\"RequestedAt\"-interval '25 hours' WHERE \"CorrelationId\"='$1' AND \"CurrentState\"='AwaitingApproval'"; }
# after only: deadline and rejection reason
lrow()     { pg "SELECT \"CurrentState\"||' | deadline_set='||(\"ApprovalExpiresAt\" IS NOT NULL)||' | decided='||(\"DecidedAt\" IS NOT NULL)||' | reason='||coalesce(\"RejectionReason\",'-') FROM $ROWS WHERE \"CorrelationId\"='$1'"; }
# list <label> <token> [query]: prints the status; body in $TMP/<label>.json
list()     { curl -s -m 30 -D "$TMP/$1.h" -o "$TMP/$1.json" -w '%{http_code}' "$AH/api/approvals${3-?status=pending}" -H "Authorization: Bearer $2"; }
# one line per item, with no name and no reason text
listed()   { python3 -I -c 'import json,sys
d=json.load(open(sys.argv[1])); print("total=%d items=%d" % (d["totalPending"], len(d["items"])))
for i in d["items"]: print(i["approvalReference"], i["actionType"], i["orderId"], i["amount"], "name=%s" % bool(i["requestedByName"]), "cannotApprove=%s" % i["cannotApprove"])' "$TMP/$1.json"; }
# reject <label> <token> <ref> <reason>
reject()   { curl -s -m 60 -D "$TMP/$1.h" -o "$TMP/$1.json" -w '%{http_code}' -X POST -G "$AH/api/approvals/$3/reject" --data-urlencode "reason=$4" -H "Authorization: Bearer $2"; }
notes()    { svclog notification-service "$1" | grep -oE '"outcome":"[A-Za-z]+"'; }
```

### Order of the steps

- **Before:** S, L, E, R, N, then P.
- **After:** S first, because it is about the first start; then E, G, L, R, U, N, F, and O if the user can
  help.

The orders are back at their seed state at every AppHost start. The saga rows stay.

### S. The first start: actions left from before (FR-007, FR-008; SC-003)

Feature 030's drill left `519a073a-51fc-438f-883c-2ddd3304974a` (a refund on ORD-0005) in `Executing` on
2026-12-23.

- **Before.** `states`; `arow 519a073a…`; runbook query 2.
- **After.** Note the time at which `ready` returns, then look every 10 s for up to 3 minutes. Afterwards:
  `states`, `arow 519a073a…`, queries 1 and 2, `notes` for this reference and for ORD-0006's from step P,
  `order ORD-0005`, and the orchestrator's `order_action.expired` and
  `order_action.reconciliation_required` lines.

| | Expected |
|---|---|
| Before | `Executing`, and query 2 (two minutes) lists it |
| After | within a minute, no action older than 24 hours is waiting: each is `Expired`, with one `Expired` notification and one log line with `sweep`. Within three minutes, `519a073a…` is `Failed`, `RequiresReconciliation`, `execution_unconfirmed`, with one error log, one notification and the counter at 1 for that reason. ORD-0005 is at its seed state. Query 1 lists the action, and query 2 (three minutes) is empty |

### L. The list (FR-015 to FR-020, FR-025; SC-004, SC-007)

- **Setup (after).** alice requests a refund on ORD-0001 and one on ORD-0011, bob one on ORD-0003. Clear the
  requester of ORD-0011's by SQL (`RequestedByIssuer`, `RequestedBySubject`, `RequestedByName`).
- **Action.** `list l1 "$BOB"`, then `listed l1`. Take ORD-0001's reference from that answer only, and
  approve it as bob. Then the refusals: carol's token, no token, `?status=all` and no `status`.

| | Expected |
|---|---|
| Before | `404` |
| After | `200`, oldest first; bob's own has `own_request`, ORD-0011's has `requester_unknown`, ORD-0001's none. The approval answers `Executed`. The refusals: `403`, `401`, `400`, `400`. The pending gauge matches `totalPending` within one interval |

### E. An action whose window has closed (FR-002, FR-005; SC-001)

- **Before.** alice: "Refund 10.00 on order ORD-0004". `backdate` it, then bob approves it.
- **After.** Use ORD-0006's action, which step S expired. bob approves it, then rejects it with a reason.

| | Expected |
|---|---|
| Before | `200`, `Executed`: a request older than a day still moves money. ORD-0004 is refunded |
| After | both `200`, `Expired`, with the same closing time in the message; the row is unchanged, with no reason and no decider; ORD-0006 is untouched; still one notification |

### G. The gate, before the sweep has run (FR-003; after only)

alice requests a refund on ORD-0004. Set its `ApprovalExpiresAt` to a minute ago by SQL, and approve it as
bob straight away.

**Expected:** `200`, `Expired`; ORD-0004 is untouched; one notification; the log line says `gate`. If it says
`sweep`, the check came first: repeat the step.

### R. A rejection with a reason (FR-021 to FR-023; SC-006)

alice: "Refund 12.00 on order ORD-0002". bob rejects it with a unique reason, such as
`drill-032 duplicate request`. After only: first try 501 characters.

| | Expected |
|---|---|
| Before | `200`, `Rejected`. The table has no column for the reason, and the notification does not contain it |
| After | 501 characters: `400`, and the action is still waiting. Then `200`, `Rejected`; `lrow` shows the reason; the notification ends with `Reason: drill-032 duplicate request` |

### N. The normal path (FR-030)

alice: "Refund 15.00 on order ORD-0007". bob approves it.

**Expected, before and after:** `200`, `Executed`, within a few seconds; the row is `Completed`; the order is
refunded once; one `Executed` notification.

### P. Two actions left waiting (before only)

alice requests a refund of 20.00 on ORD-0006 and one of 20.00 on ORD-0010. `backdate` ORD-0006's. Decide
neither. Note both references for the after run.

### U. An action that waited across the upgrade (FR-032; after only)

bob approves ORD-0010's from step P.

**Expected:** `200`, `Executed`. In the list before that, its expiry is its request time plus 24 hours.

### F. The orchestrator does not answer (FR-019; SC-005; after only)

`kill -STOP` the orchestrator's process, `list f1 "$BOB"`, then `kill -CONT` it and list again.

**Expected:** `504` after about 5 s, saying that this does not mean that nothing is waiting; then `200`.

### O. An outage longer than the limit (FR-008; after only, optional)

This is feature 030's step D1 with a longer outage: stop order-service, approve a refund on ORD-0008 as bob,
kill the orchestrator while the order change is in flight, resume order-service, and wait 130 s. **The user**
then starts the orchestrator from the dashboard.

**Expected:** the action ends `Executed`, with no `order_action.reconciliation_required` and one notification.
The integration tests do not cover this case. The spike did ([research.md](research.md) D5).

### Checks after the drill (SC-008, SC-009)

- `refusals` since the start of the after run: 0.
- Search the drill log, the notes and the orchestrator's and AgentHost's log lines for `amqp://`, `Bearer`,
  `eyJ`, `alice`, `bob` and `carol`. Names may appear only in the drill's own step labels. The response files
  in `$TMP` hold display names, and are deleted at the end.
- Every process that was stopped is running again, and `frontend/package-lock.json` is restored.
