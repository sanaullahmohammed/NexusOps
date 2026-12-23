# Contract: Deadlines and Outcomes

What the action saga does when a deadline passes, and what every message does in every state
(research.md D1 to D7; spec FR-001 to FR-014). The deadlines themselves are in
[data-model.md](../data-model.md) §3.

In the texts, `{id}` is the order id, `{n}` the configured limit in seconds, and `{time}` the action's
deadline as `yyyy-MM-dd HH:mm:ss` in UTC.

## How a deadline takes effect

- **By the sweep**, the orchestrator's periodic check. It finds the overdue actions and sends the saga one
  `OrderActionOverdue` for each.
- **By the gate.** A decision that arrives after the approval deadline ends the action at once, before
  the sweep has found it.

Both go through the saga, which compares the action's own current deadline with its clock. It acts only
if that deadline has passed, whatever the message is. An answer, the record and the notification are
committed together, and of two messages that meet, one wins and the other is handled again against the
new state.

## The approval gate

A decision on an action in `AwaitingApproval` is checked in this order:

| # | Check | Result |
|---|---|---|
| 1 | the message has no decider | faults, as today. AgentHost never sends one |
| 2 | the deadline has passed (new) | the action expires, and the answer is `Expired` |
| 3 | approve only: no requester is recorded | `RequesterUnknown`; still waiting, as today |
| 4 | approve only: the caller is the requester | `SelfApprovalRefused`; still waiting, as today |
| 5 | none of these | the decision takes effect |

## Every message in every state

New behaviour is in **bold**. "Ignored" means that nothing changes and nothing fails.

| State | `OrderActionOverdue` | `Approve`, `Reject` | `OrderActionExecutionCompleted` | `ActionValidationCompleted` |
|---|---|---|---|---|
| no such action | **ignored** | `NotFound` | ignored | ignored |
| `Validating` | **ends as failed, if overdue** | faults, as today: nobody has the reference yet | faults, as today | the validation's result |
| `AwaitingApproval` | **expires, if overdue** | the gate above | faults, as today | **ignored, logged** |
| `Executing` | **ends as unconfirmed, if overdue** | `AlreadyDecided`, no outcome yet | the execution's result | **ignored, logged** |
| `Completed` | **ignored** | `AlreadyDecided` | ignored, logged | **ignored, logged** |
| `Rejected` | **ignored** | `AlreadyDecided` | faults, as today | **ignored, logged** |
| `Expired` (new) | **ignored** | **`Expired`** | **ignored, logged at `Warning`** | **ignored, logged** |
| `Failed`, with an outcome | **ignored** | `AlreadyDecided` | **corrects the record, if the reason is `execution_unconfirmed`**; otherwise ignored, logged | **ignored, logged** |
| `Failed`, no outcome | **ignored** | `NotFound` | ignored, logged | **ignored, logged** |

## An action expires

- State `Expired`, `CompletedAt` set, the deadline stored if it was not. No decider, no `DecidedAt`, no
  outcome and no reason.
- One notification, `Outcome` = `Expired`, `Message`:
  `The refund for order {id} expired without a decision. Nothing was executed.`
  (or `The cancellation for order {id} …`).
- Log `order_action.expired`, and the counter.
- The answer to a decision, now and later: status `Expired`, no outcome, message
  `The approval window for this action closed at {time} UTC without a decision. Nothing was executed. Request the action again.`

## An execution never reports back

- State `Failed`, outcome `RequiresReconciliation`, reason `execution_unconfirmed`, `CompletedAt` set.
- The description, stored and sent in one notification:

| Action | Text |
|---|---|
| refund | `Refund for order {id}: the execution did not report back within its limit ({n} s), so none, some or all of the change may have been made. Check the order before acting.` |
| cancellation | `Cancellation for order {id}: the execution did not report back within its limit ({n} s), so none, some or all of the change may have been made. Check the order and the stock before acting.` |

- Feature 030's `order_action.reconciliation_required` error log and counter, with the new reason.
- No answer is sent, and nothing is executed.
- A real result that arrives after the limit, but before a check has ended the action, counts as usual.
- A later decision: `AlreadyDecided`, with the outcome and
  `This action has already been decided. Outcome: RequiresReconciliation. {description}`, as for
  feature 030's reasons.

## A late real result

The first `OrderActionExecutionCompleted` for such an action:
- replaces the outcome, the description, the reason, the prior status and `CompletedAt`. `Executed`
  moves the action to `Completed`;
- logs `order_action.outcome_corrected` at `Warning`;
- sends one more notification, with the real outcome and description;
- if the real outcome is `RequiresReconciliation`, is also logged and counted as such, with its own
  reason.

Any further one is ignored, and logged as `order_action.completion_ignored`.

## A validation never reports back

- State `Failed`, no outcome, `CompletedAt` set.
- Log `order_action.validation_expired` at `Warning`. No notification, and no answer to the requester,
  whose own wait ended after 10 s.
- A later decision: `NotFound`, as for any action that failed validation.

## A rejection with a reason

- `RejectionReason` is stored with the decider, word for word. A blank reason is stored as null.
- The notification's `Message`: `The refund for order {id} was rejected. Reason: {reason}`. Without a
  reason it ends after `rejected.`, as today.
- A reason sent for an action that is already decided or has expired is dropped.

## Delivery

- **Record and notification**: once per event, under one transaction.
- **Logs and counters**: at least once. The saga writes them before the commit, so a retry after a
  concurrency conflict repeats them.
- **The remaining gap**: if the orchestrator crashes between the commit and the sending, the notification
  goes out when the message that caused it is redelivered. An outage longer than that message's
  time-to-live loses the notification, not the record: one hour for the sweep's message, 25 s for an
  approval, 5 s for a rejection (research.md D12).
