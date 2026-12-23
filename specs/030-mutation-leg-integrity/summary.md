# Feature 030 summary: mutation-leg integrity

**Closes** ISSUES.md REL-5 (no idempotency on the mutation legs), REL-11 (a reversal accepts any target
status) and REL-4 (a failed reversal is silent). It also fixes a regression from feature 028: failed
messages looped instead of being set aside. **Branch** `030-mutation-leg-integrity`, on master `418c036`.
**Date** 2026-12-23.

## What changed

- **A repeat is recognised.** Every mutation leg recognises a repeat by the action's reference, the saga
  `CorrelationId` that already travels on each leg. order-service and inventory-service each keep an
  in-memory per-reference ledger, so a repeat answers what the first run did. A redelivered
  `BeginOrderActionExecution` now ends `Executed`.
- **A reversal undoes only its own change.** `CompensateOrderMutation` is decided by the reference's
  ledger record. A reversal for a change never made, or a mismatching one, answers `Success: false` with
  a `FailureReason` and changes nothing.
- **Four outcomes, and an honest one for the unconfirmed.** `Executed`, `Failed`, `FailedAndCompensated`
  and the new `RequiresReconciliation`, with five reasons (`order_unconfirmed`, `restock_unconfirmed`,
  `compensation_refused`, `compensation_failed`, `compensation_unconfirmed`). Each outcome has a
  description that says which legs were confirmed, failed or unconfirmed. The saga row records the
  description and the reason in two new nullable columns.
- **An operator signal.** When the saga records `RequiresReconciliation` it logs
  `order_action.reconciliation_required` at `Error` and counts `nexusops.order_action.reconciliation_required`
  (tags `action_type` and `reason`). Neither carries an identity. README.md holds the runbook: two queries
  and a per-reason table.
- **Failed messages are set aside again.** The four participants that own consumer endpoints gained read
  on their own `_error` and `_skipped` names, and every receive endpoint of the orchestrator and the
  domain services sets `PublishFaults = false`. No new publisher, and no right on another participant's
  names.
- **Contracts.** Additive only: `RequiresReconciliation = 3`, the optional `ReconciliationReason` on
  `OrderActionExecutionCompleted` and the optional `FailureReason` on `OrderMutationCompensated`. No message
  type was added, and `NexusOps.Contracts/Bus/` is unchanged.

## Live drill: same AppHost volumes, before on `418c036`, after on the integrated branch

Logs: `_handoff/030-drill/before-drill.log` and `after-drill.log`; notes in `before-notes.md` and
`after-notes.md`. D4 is the set-aside drill, whose poison is F0's `"correlationId":"not-a-guid"`.

| Step | Before | After |
|---|---|---|
| D3. A reversal for a change never made (ORD-0006) | `Success=True`; ORD-0006 moved from `delivered` to `pending` | `Success=False`, "No change is recorded for this reference."; ORD-0006 stays `delivered`; order-service logs `order_mutation.compensation_refused … unknown_reference` |
| N. A normal approval (ORD-0002 refund 15.00) | `200` in 0.27 s, `Executed` | `200` in 0.47 s, `Executed`; row `Completed \| Executed`; notification `Executed` |
| D1. The orchestrator killed mid-action (ORD-0004 refund 25.00), restarted from the dashboard | Order refunded, but row `Failed \| Failed` and notification `Failed` | Row `Completed \| Executed`; the order refunded once; one `order_mutation.replayed`; notification `Executed` |
| D2. A cancellation whose stock release times out (ORD-0008) | `200` in 5.19 s, `Failed`, "…Manual reconciliation may be required"; no log, metric or queryable record; the late release landed (60 to 61) | `200` in 5.33 s, `RequiresReconciliation`, reason `restock_unconfirmed`, "the order was cancelled (confirmed). The stock release was not confirmed … The order was not reverted."; one `order_action.reconciliation_required` log; counter 1 on the dashboard (`reason=restock_unconfirmed`, `action_type=cancellation`); notification `RequiresReconciliation`; the late release landed and the record stayed |
| D4. One undeserialisable `BeginOrderActionExecution` | Looped about every 26 s; 3 `access_refused` for `MassTransit:ReceiveFault` in 60 s; approval `504` in 23.49 s; row `Executing`; no `_error` queue | Set aside in `OrderActionExecution_error`; approval `200` in 0.19 s, `Executed`; ORD-0005 refunded once; 0 `access_refused` |
| U. A refund left pending before the upgrade (ORD-0007, 20.00) | `AwaitingApproval` | Approved after the upgrade: `200`, `Executed`; ORD-0007 refunded |
| Runbook query 1 | n/a | D2's reference, `restock_unconfirmed` |
| Runbook query 2 | n/a | The before run's D4 action (ORD-0005, `Executing` since 03:57:13), which the purge left stuck |
| `access_refused` over the run | Present in D4 | 0 |

SC-008: no `amqp://`, `Bearer` or `eyJ` in the logs or notes. Caller names appear only in step labels.

## Tests

| Suite | Before (master) | After |
|---|---|---|
| `dotnet test NexusOps.deployable.slnf` (offline, CI on every PR) | 530 | **635/635** (105 new) |
| `NexusOps.IntegrationTests` (Docker, CI on push to master) | 26 | **30/30** (4 new: a repeated approval executes once, a reversal for a change never made is refused, a poisoned message is set aside while another approval executes, a failing request's fault reaches its caller) |
| Evaluation dataset `--validate-only` | pass | pass |
| notification-service `tsc --noEmit` | pass | pass |

The security sweep (T051, `_handoff/030-impl/sweep.md`) passed:
- no credential in any tracked or new file (the only `amqp://` strings are two `dummy:dummy` placeholders in an offline test);
- no new log, metric tag or column carries an identity;
- `NexusOps.Contracts/Messages/` changed only by the two optional fields and a doc comment, and `Bus/` is unchanged;
- exactly one migration, adding two nullable columns;
- `appsettings*.json`, `NexusOps.ServiceDefaults/`, `notification-service/`, `.github/workflows/` and `NexusOps.WorkflowOrchestrator/Program.cs` are unchanged;
- the rights snapshot changed only by the four owners' read on their own `_error` and `_skipped` names.

## F0's verdict (T001), in short

Run on a scratch broker with 028's rights, with and without the read grant (`_handoff/030-f0/verdict.md`):
1. **Poisons.** With the read grant and `PublishFaults = false`, all three poisons land in `_error` with no `access_refused`. A deserialisation fault is not retried; the others are retried 4 times first.
2. **Faults still reach callers.** A failing request's caller gets its fault in 940-968 ms, and the action stays `AwaitingApproval`.
3. **Other work is unaffected.** In every "after" run the other pending refund executed exactly once.
4. **Every poison loops under 028's rights.** Two of them loop on a refused fault publish about every 20 s. The third answers its caller, but its move to `_error` is refused (read), so it hot-loops about every 2 s until its time-to-live expires, and then it is in neither queue.
5. **The poisons chosen** for T046/D4 and T047 are an undeserialisable `BeginOrderActionExecution` and an `ApproveOrderAction` with no decider.
6. **Q6: the domain services loop too.** An undeserialisable message at order-service publishes a `ReceiveFault` whatever the sender intended, the publish is refused, and the message is redelivered about every 26 s. With `PublishFaults = false` it goes to `ExecuteOrderMutation_error` with no refusal. This led to the domain services' `PublishFaults` change, which contracts/failed-messages.md had said was unnecessary.

## Deviations from the plan

1. **The domain services also set `PublishFaults = false`** (F0 Q6; lane "faults", part 2). contracts/failed-messages.md said their bus setup was unchanged since they consume only requests. A message that cannot be deserialised never reaches a consumer, and MassTransit still publishes a `ReceiveFault`. A shared helper, `DisableFaultPublishingOnConfiguredEndpoints` in `NexusOps.Messaging`, serves all four hosts. The offline test uses a recording proxy and does not re-verify Q6's broker behaviour; inventory-service and product-service were not run live.
2. **The detail is stored and repeated for every outcome**, not only `RequiresReconciliation` (lane C). A later `/approve` on an `Executed`, `Failed` or `FailedAndCompensated` row now reads `… Outcome: <value>. <ExecutionDetail>`. The contract's table row shows only the `RequiresReconciliation` case, so it should say "every outcome". A row from before the upgrade keeps `… Outcome: <value>.`.
3. **A reversal refused with no `FailureReason`** (an older order-service omits it) reads "The reversal was refused: no reason was given." The contract is silent on the null case (lane C).
4. **`{ActionType}` in the log is the enum name** (`Refund`, `Cancellation`); the metric tag is lowercase, as the contract specifies.
5. **A faulted order-leg consumer now reads as a confirmed `Failed`** with prior status `unknown`, where the old code folded every non-timeout exception into the same `Failed` text (lane C).
6. **One `LegDisposition` enum** (`Applied`, `Refused`, `Replayed`, `KeyConflict`, `Mismatch`) serves both the order service's execute and compensate paths, with `OrderMutationDecision` and `OrderCompensationDecision` as the return records (lane A), instead of the per-method sets tasks.md lists.
7. **A failed reply never faults.** The order-service and inventory-service consumers swallow an exception from `RespondAsync`, including a cancellation at host shutdown. The change stays recorded and the executor classes the leg unconfirmed (lane A).
8. **The compatibility tests' namespace is `NexusOps.Tests.ContractCompatibility`**, not `NexusOps.Tests.Contracts` (Foundation): the latter shadows `NexusOps.Contracts` in other test files (CS0234).
9. **The model snapshot's `ProductVersion` was set back to `10.0.11`** after `dotnet-ef` bumped it to `10.0.16` (lane C), so the snapshot changes only by the two columns.
10. **Tests were not always seen failing first** (rule 8). Lane A wrote the reversal with the execution in one file, lane "faults" wrote T040 and T037 in one pass (a mutation check covers it), and the integration tests were written against already-integrated code (lane E).
11. **Two integration-test flakes, both fixed** (lane E). The test bus host now sets `WaitUntilStarted = true`; the first flake (a 30 s timeout in the reversal test, seen once) is a hypothesis, not a proven cause. The saga answers from inside its transition, so the repeat tests wait for `Completed` before reading the row.
12. **`ResourceLoggerService.WatchAsync`** (Aspire.Hosting) needs the resource itself, not its name, to read the broker log (lane E). The tests count `access_refused` lines before and after each case, since earlier tests cause refusals legitimately.
13. **Poison-depth checks assert a rise of one** from a baseline taken before the case, rather than exactly one, in case an earlier test left a message in `_error`. T045 and T047 share ORD-0009, which neither changes (lane E).
14. **README.md's testing paragraph** was written before the integration tests landed (docs lane, part 1); its wording matches the cases in the table above.
15. **D1 needs a person.** The Aspire CLI cannot attach to an AppHost started with `dotnet run`, so the drill restarted the orchestrator with the dashboard's Start button.
16. **Process side effect, not a code change.** Each AppHost run rewrote `frontend/package-lock.json`. It was restored after each run.

## Residual risk

- **An execution that never completes stays `Executing`.** Nothing expires it, and runbook query 2 finds it. The before run's purged D4 action (ORD-0005) is a live example, and it was the one row query 2 returned. It is a new register entry, to be decided with REL-3 (`_handoff/030-register-followup.md`).
- **ACC-1.** The domain services keep their orders and ledgers in memory. After a restart the orders are at their seed state and the ledgers are empty, so a repeat of an earlier action applies again. The runbook says so.
- **The signal is at-least-once.** A saga retry after a concurrency conflict can repeat the log and the count.
- **A timed-out leg is not asked a second time.** It ends `RequiresReconciliation`. The legs are now idempotent, so a bounded retry would be safe; it needs the timeout budget re-derived (REL-1, QUA-3).
- **Out of scope, unchanged:** an operator endpoint and a "reconciled" state, refusing a second pending action on one order at request time, durable domain services, and fault-exchange rights.
