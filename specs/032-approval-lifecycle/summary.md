# Feature 032 summary: approval lifecycle

**Closes** ISSUES.md REL-3 (approvals wait forever), REL-12 (an execution that never completes stays
`Executing`), QUA-9 (approvers cannot find pending actions) and QUA-11 (`/reject` drops its reason).
**Branch** `032-approval-lifecycle`, on master `c8a253c`. **Date** 2026-12-23.

## What changed

- **An undecided action expires.** After the approval window (24 hours by default) it ends as `Expired`.
  Nothing is executed, and one notification says so. The approval gate checks the deadline itself, so a
  late approval can never execute the action, even if the periodic check has not found it yet.
- **An execution is bounded.** If it does not report back within 120 seconds, the action ends as
  `RequiresReconciliation` with the new reason `execution_unconfirmed`. It is never executed again. The first
  real result that still arrives corrects the record once. A validation is bounded too, at 30 seconds.
- **Approvers can list what is waiting.** `GET /api/approvals?status=pending` returns up to 50 actions,
  oldest first, with the total, and says for each whether the asking approver may approve it.
- **A rejection keeps its reason**, in the record and in the notification. More than 500 characters is refused.
- **Signals.** One counter, two gauges and six log events, none with an identity or a reason that a person
  wrote.
- **How.** A hosted service looks for overdue actions at start and every 15 seconds, and sends each one to its
  saga, which compares the action's own deadline with the clock and decides. All deadlines come from one
  class.
- **Governance.** Constitution 2.1.0: Principle III allows a notification that only reports that a requested
  action ended without being executed.
- **Contracts.** Additive: `Expired = 6`, the sixth reconciliation reason, two message types and one response
  type, each with one permitted publisher. One migration, with two nullable columns and an index. No new
  package, and no change to the AppHost, either `Program.cs`, the domain services or notification-service.

## Live drill: same AppHost volumes, before on `c8a253c`, after on the integrated change

Logs: `_handoff/032-drill/before-drill.log` and `after-drill.log`; notes in `before-notes.md` and
`after-notes.md`.

| Step | Before | After |
|---|---|---|
| S. Actions left waiting | Four had waited about 2,515 h, and could still be approved | These four and step P's ORD-0006 had expired by the first look, as the stack became ready. Each: no decider, no outcome, one `Expired` notification, one log line |
| S. The action that 030's drill left stuck (ORD-0005) | `Executing`, listed by runbook query 2 | Ended about two minutes after the start: `RequiresReconciliation`, `execution_unconfirmed`, one `Error` log, one notification. Query 1 lists it, query 2 is empty, ORD-0005 is unchanged |
| E. A decision after the window closed | A refund requested 25 h earlier was approved and `Executed` | Approving and rejecting the expired action both answered `200`, `Expired`, with the same closing time. The row and the order did not change |
| G. An approval before the periodic check | n/a | `200`, `Expired`, logged with `gate`; the order is untouched, one notification |
| L. The list | `404` | `200`, four items, oldest first, each marked correctly. bob approved one by the reference from the list: `Executed`. Refusals: own request `403`, unknown requester `409`, no approver role `403`, no token `401`, another status or none `400` |
| R. A rejection with a reason | `Rejected`; the reason was in no column and not in the notification | 501 characters: `400`, still waiting. Then `Rejected`, with the reason in the row and the notification, and in no orchestrator or AgentHost log line |
| U. An action that waited across the upgrade (ORD-0010) | `AwaitingApproval` | Listed with an expiry one day after its request. Approved: `Executed` |
| N. The normal path (ORD-0007) | `200` in 0.07 s, `Executed` | `200` in 0.11 s, `Executed`; refunded once, one notification |
| F. The orchestrator does not answer | n/a | The list: `504` in 5.0 s, "This does not mean that nothing is waiting."; `200` once it resumed |
| O. The orchestrator killed in mid-execution and away for longer than the limit (ORD-0008 refund 10.00) | n/a | The approver got `504`, and the row stayed `Executing` while it was down. After the start: `Executed`, refunded once, one notification, and no reconciliation signal |
| `access_refused` over the run | 0 | 0 |

On the dashboard, with one action waiting, the user read `nexusops.order_action.pending` 1, a growing
`pending.oldest_age`, `nexusops.order_action.expired` 6 and `nexusops.order_action.reconciliation_required` 1
(`execution_unconfirmed`), as expected.

No credential, token or caller name is in the services' log lines, the drill logs or the notes, apart from the
drill's own step labels.

## Tests

| Suite | Before (master) | After |
|---|---|---|
| `dotnet test NexusOps.deployable.slnf` (offline, CI on every PR) | 635 | **863/863** (228 new) |
| `NexusOps.IntegrationTests` (Docker, CI on push to master) | 30 | **35/35** (5 new) |
| Evaluation dataset `--validate-only` | pass | pass |
| notification-service `npm run typecheck` | pass | pass |

**The race (SC-002).** 100 approvals are each sent within half a second of their action's deadline, while a
second publisher sends an overdue message at the deadline. Every action ended with one outcome, one
notification and an answer that agrees with the record. The suite ran three times. Two runs recorded the
split: 47 approved and 53 expired, then 48 and 52.

The security sweep (T057, `_handoff/032-impl/sweep.md`) found nothing.

## T001's verdict, in short

Run on scratch containers before the implementation (`_handoff/032-verify/verdict.md`). All three facts were as
the design assumed:
1. the list's route works under the generated rights: `agent-host` is answered, a request with no caller comes
   back as a fault, and `order-service`'s request is refused;
2. a setting reaches the orchestrator through the integration tests' fixture;
3. an orchestrator of the old version sets `OrderActionOverdue` aside and keeps working.

## Deviations from the plan

- **T003.** The lanes did not wait for a commit of the design files. They started from `c8a253c` and read the
  design in the main checkout.
- **Foundation.** The settings' validator and the `TimeProvider` are registered with `TryAddSingleton`, so that a
  test's own clock wins. The backlog query projects into the constructor of `PendingBacklog`; this was run on
  PostgreSQL 18.3 with all four migrations. The gauges' tests came with the periodic check, not before it.
- **The saga.** It adds `ApprovalWindow` to the current time itself when an action starts waiting, because the
  policy answers for the current state, which is still `Validating` at that moment. A correction that stays in
  `Failed` makes no second transition.
- **The periodic check.** Its tests were written before the code but not run red first; removing the late
  disposal of the scope makes four of them fail. In review, a late fault is now observed also when a call ends
  just after its wait, and the test of the first check no longer depends on a 900 ms limit.
- **AgentToolListTests** uses MassTransit's test harness, because the tool registration needs a bus.
- **Integration tests.** One reader of notification-service's queue serves the whole run, because a second one
  would take messages away from the first.
- **T058** ran after T059, because the drill had a deadline (its tokens and step U's window). The code did not
  change in between.

## Residual risk

- A lost execution is reported and not repaired (REL-1). An operator checks the order and the stock.
- A crash between the commit and the sending, followed by an outage longer than the triggering message lives,
  loses one notification. The record is right either way (research D12).
- An orchestrator that never stays up as long as the execution limit never ends an executing action. Runbook
  query 2 shows it.
- After a fix by hand, moving the action's message back from the error queue would release the stock a second
  time. README.md warns about it.
- Log lines and counters are at-least-once: a saga that is retried after a concurrency conflict repeats them.
- The orders and their records are in memory (ACC-1).

ISSUES.md does not change in this feature's pull request (research D17). The follow-up is drafted in
`_handoff/032-register-followup.md`.
