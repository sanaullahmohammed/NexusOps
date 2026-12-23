# Contract: Bus Messages, Upgrade and Rollback

The messages this feature adds, who may send them, and how to deploy it and take it back (research.md
D8 and D12 to D14; spec FR-007, FR-031 and FR-032).

## Messages

| Message | Class | Publisher | Goes to | Time-to-live |
|---|---|---|---|---|
| `OrderActionOverdue(CorrelationId)` | internal | workflow-orchestrator | `OrderActionSagaState` (existing) | 1 hour |
| `ListPendingOrderActions(Caller)`, a request | human authority | agent-host | `PendingOrderActions` (new) | 5 s, the caller's timeout |
| `PendingOrderActionList(Items, TotalPending)`, a response | response | workflow-orchestrator | the requester's own reply endpoint | the request's |

- **`OrderActionOverdue`** says only which action to look at. It is safe to lose, repeat or delay: the
  saga checks the deadline itself, and the next check finds the action again.
- **`ListPendingOrderActions`** carries the authenticated caller, whom AgentHost takes from the token as
  for a decision. A request without a caller faults. The caller is not logged.
- `NotificationRequested` is unchanged, with `Outcome` = `Expired` as a new value. notification-service
  passes it through as text.

## Rights (feature 028)

One row each for the two new routes in `BusDeclaration`, and the new response type in `ResponseTypes`:

| Participant | Gains |
|---|---|
| `agent-host` | configure and write on `NexusOps.Contracts.Messages:ListPendingOrderActions` |
| `workflow-orchestrator` | configure, write and read on `NexusOps.Contracts.Messages:OrderActionOverdue`; configure and read on `…:ListPendingOrderActions`; its endpoint `PendingOrderActions` with `_error` and `_skipped` |
| all others | nothing |

The sixth human-authority message keeps the rule: only `agent-host` may state who a caller is. The rights
snapshot (`NexusOps.Tests/Bus/Snapshots/rabbitmq-rights.txt`) changes by exactly these names.

## Upgrade

1. **Load the broker definitions.** This must come first. Without them the new orchestrator's saga
   endpoint does not start, and its bus reports `Unhealthy`.
2. **Decide about old pending actions.** At its first start, the new orchestrator expires every action that
   has waited longer than the window, and sends one notification for each. To keep them, set
   `OrderAction__ApprovalWindowMinutes` high enough before this step. This query shows how long each has
   waited:

   ```sql
   SELECT "CorrelationId", "OrderId", "ActionType", now() - "RequestedAt" AS waiting
   FROM "OrderActionSagaState" WHERE "CurrentState" = 'AwaitingApproval' ORDER BY "RequestedAt";
   ```

3. **Replace the orchestrator.** Stop the old one, then start the new one. It applies the migration at
   start: two nullable columns and an index.
4. **Replace AgentHost.**

The domain services and notification-service do not change. Locally, the AppHost does all of this in one
start.

**A window that was raised for the upgrade** can be lowered again once those actions are decided. An
action without a stored deadline follows the current setting, so lowering it earlier expires them.

| Open action at the upgrade | What happens |
|---|---|
| waiting, longer than the window | expires at the first check, also with no recorded requester |
| waiting, not as long | can be decided until its request time plus the window, then expires |
| executing | gets the full limit from the start, then its real result or `execution_unconfirmed` |
| validating | ends as failed at the first check |

**Mixed versions:**

| Mix | Behaviour |
|---|---|
| new orchestrator, old AgentHost | works. `Expired` shows as the number `6` with the right message, there is no list, and a reason has no length limit |
| old orchestrator, new AgentHost | works as before. The list answers `504` |
| old and new orchestrator together | **avoid.** The old one can approve an action past its deadline, fails on an expired one, drops rejection reasons, and sets `OrderActionOverdue` aside in `OrderActionSagaState_skipped` |

## Rollback

Put the old orchestrator back, then the old AgentHost. The new columns, index and queue do no harm, and
the new rights can stay.

- **Expired actions can never execute.** The old version does not know the state: a decision on one fails
  with `500` and changes nothing. This optional statement gives the readable answer `NotFound` instead:

  ```sql
  UPDATE "OrderActionSagaState" SET "CurrentState" = 'Failed' WHERE "CurrentState" = 'Expired';
  ```

  After a later upgrade, those actions stay `Failed` and answer `NotFound`.
- **Waiting actions stop expiring**, and an execution that never reports back stays `Executing`.
- **`execution_unconfirmed` records stay as they are.** The old version ignores a late real result.
