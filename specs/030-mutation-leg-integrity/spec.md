# Feature Specification: Mutation-Leg Integrity

**Feature Branch**: `030-mutation-leg-integrity`

**Created**: 2026-12-10

**Status**: Draft (clarified 2026-12-10)

**Input**: User description: "Mutation-leg integrity for approved order actions (ISSUES.md REL-5, REL-11, REL-4). When an approved refund or cancellation executes, the operator must be told the true outcome and the order must not be left silently inconsistent, even when a message is redelivered, a leg is retried, or the compensating reversal fails. Today, read from the code at 418c036 (a design spike is verifying each): (1) a redelivered or retried execution reports a refund or cancellation that already happened as Failed ("Order is already refunded."), and a redelivered cancellation never sends its inventory release; (2) when the compensating reversal fails or times out, the action is still reported FailedAndCompensated with "the order was reverted", and nothing signals an operator; (3) CompensateOrderMutation sets the order to whatever status the message names and answers success even when it changed nothing; (4) two executions on one order can both pass the eligibility check, because check and apply are not atomic. Goals: each mutation leg (order mutation, inventory restock, compensation) recognises a repeat of the same approved action by its key and answers with the original result; a compensation reverts only the mutation it names, only while the order is still in the state that mutation produced, and reports honestly when it could not; any outcome that may leave an order inconsistent is reported as exactly that, distinct from a clean failure and from a confirmed reversal, with an operator-visible signal and a documented reconciliation procedure. Constraints: domain services stay in-memory (ACC-1); the broker rights from feature 028 stay least-privilege; the approval endpoint keeps answering within its existing timeout."

## Context

After an approver approves a refund or a cancellation, the workflow orchestrator executes it in steps, called **legs** here. Each leg is one request to one service:

- the **order change**: the order service refunds or cancels the order;
- the **stock release**, for a cancellation only: the inventory service puts the order's reserved stock back;
- the **reversal**: if the stock release is confirmed to have failed after the order change succeeded, the order service puts the order back to the status it had before.

The workflow then records the outcome (`Executed`, `Failed` or `FailedAndCompensated`), answers the approver with it, and sends a notification.

ISSUES.md registers three gaps on this path:
- REL-5: no leg recognises a repeat of itself;
- REL-11: the reversal accepts any target status;
- REL-4: a failed reversal is silent.

A first reading of the code at `418c036` suggests the register understates all three. Ranked by harm:

1. **A failed reversal is reported as a successful one.** Suppose the stock release fails and the reversal then fails too, or times out. The approver is still told "the order was reverted", the record says `FailedAndCompensated`, and the notification says the same. In fact the order stays cancelled, its stock is never released, and nothing alerts anyone. That is a false confirmation on the money path, the class of defect REL-9 was (fixed in #150). REL-4 calls it only silent.
2. **A completed action is reported as failed after a redelivery.** The workflow relies on the bus to redeliver the execution step after a crash, and it retries the step after a transient fault. Suppose either happens after the order change succeeded. The order service refuses the repeat ("Order is already refunded."), and the workflow records the action as `Failed` and notifies failure. For a cancellation it also never releases the stock. REL-5 calls the repeat "effectively idempotent": the order is not changed twice, but the outcome and the cancellation's second leg are wrong.
3. **The reversal trusts its input and always answers success.** It sets the order to whatever status it is sent. It does not check that it is undoing the change it names, or that the order is still in the state that change produced. It answers success even when it changed nothing (REL-11). Since feature 028 only the workflow orchestrator can send a reversal, so this hazard is latent rather than open.
4. **Two actions on one order can both apply.** The order service checks eligibility and then applies the change as two separate steps. Two approved actions on the same order that execute together can both pass the check and both be reported executed, and so can two deliveries of one action.

A design spike confirmed all four with tests on the real consumers and workflow:
- For each way a reversal can fail (it errors, it refuses, or it gets no answer), the outcome was `FailedAndCompensated`, "the order was reverted", while the order stayed cancelled. The reversal also answered success for a status it could not read, and for any target status.
- One failed publish, plus the orchestrator's own retry, recorded a refund that had happened as `Failed`, and told the approver so. A third trigger needs no repeat at all: an order change whose answer times out is reported as a clean failure, even though it may land moments later.
- A refund and a cancellation run concurrently on one order both reported success in 673 of 2,000 trials. In the real system this needs two approvals of one order within moments of each other.

The spike also confirmed a fifth problem, worse than suspected. Under feature 028's bus rights, when a workflow step that consumes a published message fails after its retries, the bus refuses the failure notice the workflow then publishes, and closes the channel the step consumes on. The failed message is never set aside, and comes back every 22 seconds or so. The step stops consuming for most of each cycle, and healthy messages that were in flight with it are processed again each time. A request that reached the same workflow step while a failed message looped there waited out its whole timeout, instead of getting its failure in about a second. A follow-up check found a second refusal: neither the workflow orchestrator nor a domain service may move a failed message to its own store of failed messages, so turning off the failure notice alone made the loop faster. Separately, an action whose execution step never completes stays shown as executing, with no expiry and no signal.

The spike's findings become this feature's `research.md`, and the decisions it left open are settled under Clarifications. The requirements below say what must hold, not how.

## Clarifications

### Session 2026-12-10

- Q: How should "needs reconciliation" appear in the outcome: one new value, a separate value per case, or no new value and better wording? → A: One new value, `RequiresReconciliation`, for all five cases: the order change unconfirmed; the stock release unconfirmed after the order changed; and the reversal failed, refused or unconfirmed. The specific case goes in the description, and in the log's and the metric's reason. `FailedAndCompensated` is reported only when the reversal answered success.
- Q: Should the workflow ask a step that timed out a second time? → A: No, not in this feature. A timed-out step stays `RequiresReconciliation`. Retries go to REL-1 and QUA-3, together with a validated timeout budget. The legs' worst case under the approval endpoint's 25-second timeout stays at 15 seconds.
- Q: What about an execution that never completes, and how do operators reconcile? → A: A runbook with two queries now: actions whose outcome is `RequiresReconciliation`, and actions executing for more than a few minutes. The expiry for an execution that never completes goes into a new register entry, decided together with REL-3's scheduler. No operator endpoint, and no "mark reconciled" step, in this feature.
- Q: Should this feature fix the failed-message loop that feature 028's bus rights cause? → A: Yes, in this feature, as its own slice. The workflow orchestrator and the three domain services each get read on their own failed-message and skipped-message names (`<endpoint>_error`, `<endpoint>_skipped`), and the workflow orchestrator stops publishing failure notices. The spike verified this on a scratch broker with the generated rights: a failed message is set aside after its five attempts, nothing is refused, a healthy message runs once, and a failing request's failure still reaches its caller in about a second. *(Amended after F0, 2026-12-23: the three domain services also stop publishing failure notices, since a message that cannot be read loops at their endpoints too; contracts/failed-messages.md.)*

## User Scenarios & Testing *(mandatory)*

### User Story 1 - An approved action's outcome is true even when a leg is repeated (Priority: P1)

An approver approves a refund. The order service refunds the order, and then the workflow orchestrator crashes, or hits a transient fault, before the outcome is recorded. When the execution is repeated, the order service recognises the repeat and answers with its first result. The action is recorded as executed, the approver and the notification say so, and the order is refunded once. For a cancellation, the repeat goes on to release the stock, also exactly once.

**Why this priority**: Today the record, the approver's answer and the notification all say "failed" for money that moved, and a cancellation's stock is never released. An operator who acts on that record, by requesting the refund again or by telling the customer it failed, makes things worse.

**Independent Test**: With automated tests that need no bus, deliver each leg of an approved refund and of an approved cancellation two and three times. Include the case where the first attempt's answer was lost. The order and the stock end as they would after one delivery. The recorded outcome, the approval answer and the notification match one uninterrupted run.

**Acceptance Scenarios**:

1. **Given** an approved refund whose order change succeeded, **When** the execution is repeated, **Then** the order service answers with its original result, the order is refunded once at the original amount, and the action is recorded and reported as executed.
2. **Given** an approved cancellation whose order change succeeded and whose stock release had not yet run, **When** the execution is repeated, **Then** the stock is released once and the action is recorded as executed.
3. **Given** an approved cancellation whose order change and stock release both succeeded, **When** the execution is repeated, **Then** nothing changes again and the outcome is executed.
4. **Given** a repeated leg that names the same action but a different order, action type, amount or set of lines, **When** it arrives, **Then** it is refused, nothing changes, and the refusal is logged.

---

### User Story 2 - A reversal that failed is never reported as done, and an operator is told (Priority: P1)

An approver approves a cancellation. The stock release is confirmed to have failed. The reversal of the order change then fails, is refused, or gets no answer in time.

The approver's answer, the action's record and the notification all say the order may be inconsistent and requires reconciliation. Each states what is known: the order was cancelled, the stock was not released, and the reversal either did not happen or could not be confirmed. An error is logged and a metric counts it, so that an alert can fire. An operator can list every action in this state from the durable record, and follows a documented procedure to reconcile it.

**Why this priority**: This is the one path where money and stock are known to disagree, and today it is reported as resolved.

**Independent Test**: With automated tests, make the stock release fail and then make the reversal fail, be refused, or time out. In each case:
- the outcome is `RequiresReconciliation` in the approval answer, the record, any later "already decided" answer and the notification;
- there is exactly one error log and one metric increment;
- no text claims the order was reverted.

When the reversal is confirmed, the outcome stays `FailedAndCompensated`.

**Acceptance Scenarios**:

1. **Given** a cancellation whose stock release failed, **When** the reversal is confirmed, **Then** the outcome is `FailedAndCompensated`, as today.
2. **Given** the same cancellation, **When** the reversal fails, is refused, or gets no answer in time, **Then** the outcome is `RequiresReconciliation` in the approval answer, the durable record, any later "already decided" answer and the notification, and none of them says the order was reverted.
3. **Given** an action recorded as `RequiresReconciliation`, **When** an operator follows the documented procedure, **Then** they find the action from the durable record and can tell, from what was recorded, which leg left which change in place.
4. **Given** an order change, or a stock release after a successful order change, whose answer did not arrive in time, **When** the outcome is recorded, **Then** it is `RequiresReconciliation`, not a clean failure, because the change may still land.

---

### User Story 3 - A reversal undoes only the change it names (Priority: P2)

The workflow sends the order service a reversal for an action. The order service reverts the order only if all of these hold:
- the order service made that action's change;
- the change was to that order;
- the order is still in the state the change produced.

It then restores exactly what the change replaced. Any other reversal is refused, changes nothing, and the refusal says why: a change the order service never made, a different order, or an order that has moved on since. A repeated reversal answers with the first one's result.

**Why this priority**: Since feature 028 only the workflow orchestrator can send a reversal, so a wrong one needs a workflow defect or a replayed message, not a forgery. When it happens, though, an order moves to an arbitrary status with no record of why, and the workflow believes the reversal succeeded.

**Independent Test**: Automated tests send reversals for:
- the action's own change: applied;
- an unknown action, another order, an order changed again since, and a malformed request: each refused, changing nothing, and reported as a refusal;
- an already-applied reversal, sent again: answered with the first result.

**Acceptance Scenarios**:

1. **Given** an order that the order service cancelled for action A and that is still cancelled, **When** a reversal for A arrives, **Then** the order returns to its status before A, and the answer is success.
2. **Given** no change recorded for action B, **When** a reversal for B arrives, **Then** nothing changes, and the answer is a refusal saying the change is unknown.
3. **Given** an order cancelled for action A and changed again since, **When** a reversal for A arrives, **Then** nothing changes, and the refusal says the order has moved on.
4. **Given** a reversal for A that names a different order from the one A changed, **When** it arrives, **Then** nothing changes, and the refusal says the order does not match.
5. **Given** a reversal for A that was already applied, **When** it arrives again, **Then** nothing changes, and the answer is the first result.

---

### User Story 4 - Two actions on one order cannot both apply (Priority: P2)

Two approved actions on one order execute at the same moment: for example, a refund and a cancellation, approved by two approvers. Exactly one applies. The other is evaluated against the order as the first one left it, and is refused as ineligible. Each action's recorded outcome matches what happened to the order.

**Why this priority**: It needs two approvals on one order within moments of each other, so it is rare. But when it happens, both actions are reported executed, and a cancellation's stock can be released for an order that ended up refunded.

**Independent Test**: Automated tests run two incompatible actions on one order concurrently, many times. They never both apply, and each recorded outcome matches the order's final state.

**Acceptance Scenarios**:

1. **Given** two approved, incompatible actions on one order, **When** both execute concurrently, **Then** exactly one applies, and the other is reported as a clean failure that names the reason.
2. **Given** two deliveries of the same leg at the same moment, **When** both are processed, **Then** the change applies once and both deliveries get the same answer.

---

### User Story 5 - One failing message does not hold up other approvals (Priority: P2)

A message that a workflow step cannot process, a malformed one for example, fails after its retries. It is set aside where failed messages are kept for operators, and the step goes on with the messages behind it. An approval executing through the same step runs once and gets its answer in time. A request whose handler fails gets its failure back within seconds, not at its timeout.

**Why this priority**: It is a regression from feature 028, and one bad message stalls every approval behind it. But it needs a message that fails outright, which the normal flows do not produce, and once legs recognise repeats (User Story 1), processing a message again no longer changes an order twice.

**Independent Test**: A real-bus test sends a workflow step a message that fails outright, then approves an action. The failing message is set aside after its retries, the bus refuses nothing, and the approval executes once within the approval endpoint's timeout.

**Acceptance Scenarios**:

1. **Given** a workflow step whose message fails after its retries, **When** the retries are spent, **Then** the message is set aside, the bus refuses nothing, and the step goes on with other messages.
2. **Given** a failing message on a workflow step, **When** an approval executes through the same step, **Then** it executes once, and the approver gets its outcome within the approval endpoint's timeout.
3. **Given** a request to the workflow orchestrator or a domain service whose handler fails, **When** its retries are spent, **Then** the caller gets the failure within five seconds, and the message is set aside.

---

### Edge Cases

- **The order service restarts between a change and its repeat.** Its changes are kept in memory only (ACC-1), so the change and its record are lost together. A repeat applies the change afresh, which matches the data that now exists.
- **The order service restarts between a change and its reversal.** The reversal finds no record and is refused. The action is reported as `RequiresReconciliation`, because the workflow cannot confirm what the order service now holds, and the procedure covers this case.
- **The inventory service restarts between a release and its repeat.** The same as the order service: the released stock is lost with its record, and a repeat releases it afresh.
- **A late answer.** A leg's answer arrives after the workflow has stopped waiting and has recorded `RequiresReconciliation`. The late answer changes nothing in the record; the operator reconciles.
- **A second completion for a finished action.** An action already has a recorded outcome, and a second "execution completed" arrives for it, for example from a repeated execution. The first recorded outcome stands, and the second is logged, not applied.
- **A repeat while the first attempt is still in progress.** The repeat gets the first attempt's result. The change never applies twice.
- **Actions in flight at the upgrade.** An action pending, executing or finished when the upgrade happens ends with a true outcome, or with `RequiresReconciliation`. It is never reported as executed or reverted without confirmation (FR-017).
- **A refund.** A refund has no stock release and so never needs a reversal today. A reversal of a refund, if one is ever sent, restores the refunded amount as well as the status.
- **A workflow step that fails outright.** Its message is set aside, and the step goes on with other messages (FR-013). If the failed step was an action's execution, no outcome is recorded and the action stays shown as executing. The runbook's second query finds it (FR-012), and an expiry for it is a new register entry (Clarifications).
- **Notifications.** The `RequiresReconciliation` outcome follows a human approval, so it is notified like the other execution outcomes. No notification is sent without a human decision (Principle III, as feature 010 read it).
- **Logs and records.** No new log, metric or record field carries a requester's or decider's identity, a token or a credential.

## Requirements *(mandatory)*

### Functional Requirements

**Recognising a repeat (REL-5)**

- **FR-001**: Every leg of an approved action (the order change, the stock release and the reversal) MUST be identifiable, on every delivery, by the action's reference together with the kind of leg.
- **FR-002**: A service that receives a repeat of a leg it has already applied MUST answer with the result of the first application. It MUST NOT apply anything again, or re-evaluate eligibility against the state its own first application produced.
- **FR-003**: A repeat whose identity matches a recorded leg but whose request differs (another order, action type, amount or set of lines) MUST be refused, changing nothing, and logged.
- **FR-004**: Checking an order's eligibility and applying the change MUST be one indivisible step per order, so that no two changes to one order can both be checked against the same prior state. Recording a leg and applying it MUST likewise be one indivisible step.
- **FR-005**: However often any leg is delivered or retried, an approved action MUST end with the same order state, stock state, recorded outcome, approval answer and notification as one uninterrupted execution.

**A reversal undoes only its own change (REL-11)**

- **FR-006**: A reversal MUST undo only the change made by the leg it names, restoring the state recorded before that change: the status, and any refunded amount. It MUST do so only while the order is still in the state that change produced.
- **FR-007**: A reversal MUST be refused, changing nothing, when no change is recorded for the leg it names, when it names an order other than the one changed, or when the order has moved on since the change. The refusal MUST say which.
- **FR-008**: A reversal MUST answer success only when the order is in the restored state because of this reversal or an earlier delivery of it. A repeated reversal MUST answer with the first result.

**Honest outcomes and an operator signal (REL-4)**

- **FR-009**: The workflow MUST distinguish four execution outcomes:
  - **`Executed`**;
  - **`Failed`**, a clean failure: a service confirmed it changed nothing;
  - **`FailedAndCompensated`**: a change was made, and its reversal was confirmed;
  - **`RequiresReconciliation`**, new: a change was made, or may have been made, and the workflow could not confirm that it was completed or reverted.

  `RequiresReconciliation` is one outcome with five reasons, and the description and the signal (FR-011) name the reason:
  - the order change got no answer in time;
  - the stock release got no answer in time after the order change succeeded;
  - the reversal failed, was refused, or got no answer in time.

  `FailedAndCompensated` MUST be reported only when the reversal answered success (Clarifications).
- **FR-010**: The approval answer, the action's durable record, any later "already decided" answer and the notification MUST all carry the same outcome. No description MAY claim a change or a reversal that was not confirmed. The description of a `RequiresReconciliation` outcome MUST say what is known: which legs were confirmed, which failed, and which are unconfirmed.
- **FR-011**: Every `RequiresReconciliation` outcome MUST produce an error-level log and a metric an alert can use. The log names the action's reference and the reason (one of FR-009's five). The metric is tagged with the reason, but not with the reference, which would make one series per action; an alert leads to the log and to FR-012's listing. Neither carries a requester's or decider's identity.
- **FR-012**: An operator MUST be able to list, from the durable record, every action whose outcome is `RequiresReconciliation`, with its reason. A documented procedure MUST say how to check and reconcile each reason. The procedure MUST also give a query for actions that have been executing for more than two minutes (the legs' worst case is 15 seconds), and say what to check for them. Both are queries on the durable record: there is no endpoint, and no way to mark an item resolved inside the system (Clarifications).

**A failing step stays contained**

- **FR-013**: When a step of the workflow orchestrator or of a domain service fails after its retries, its message MUST be set aside where failed messages are kept for operators. The failure MUST NOT stop the step from processing other messages, or cause any other message to be processed twice. A request whose handler fails MUST still return its failure to its caller within five seconds, rather than leave the caller waiting out its timeout. A repeated completion report for an action that already has an outcome MUST be ignored and logged, leaving the recorded outcome unchanged.

**What must not change**

- **FR-014**: Every existing flow MUST work as today:
  - refund and cancellation requests;
  - approval and rejection, including feature 025's self-approval and unknown-requester refusals;
  - a confirmed stock-release failure followed by a confirmed reversal;
  - notifications on every terminal outcome that follows a human decision;
  - the investigation workflow.

  Delivery guarantees and retries MUST be unchanged.
- **FR-015**: The approval endpoint MUST still answer within its existing timeout in this feature's worst case. Within one execution the workflow asks each leg once, and does not ask again a leg whose answer did not arrive in time (Clarifications), so the legs' worst case stays at 15 seconds.
- **FR-016**: Feature 028's bus rights MUST stay least-privilege. Any message type this feature adds MUST have exactly one permitted publisher in the bus declaration, and no participant MAY gain a right it does not need. The only new right is read for the workflow orchestrator and each domain service on its own failed-message and skipped-message names, which FR-013 needs. No participant gains any right on another participant's names (Clarifications).
- **FR-017**: An action that is pending, executing or finished when the upgrade happens MUST end with a true outcome. The plan MUST say whether old and new versions of the workflow and the services interoperate during a rolling upgrade and, if they do not, the order in which to deploy them.

**Verification**

- **FR-018**: Automated tests that need no bus MUST cover:
  - a repeat of each leg, including after a lost answer;
  - a mismatched repeat;
  - two concurrent changes to one order;
  - reversals of the action's own change, of an unknown change, of another order and of an order that has moved on, plus a replayed reversal;
  - each `RequiresReconciliation` case;
  - the outcome reaching all four places that FR-010 names;
  - a repeated completion report for an action that already has an outcome.
- **FR-019**: The end-to-end tests over the real bus MUST include at least:
  - one repeated execution that ends as executed;
  - one reversal for a change that was never made, which is refused and changes nothing;
  - one workflow step that fails outright, whose message is set aside while another approval still executes (FR-013);
  - one request whose handler fails, which returns its failure to its caller within five seconds and whose message is set aside.

  A failed reversal inside a real flow cannot be caused deterministically, so FR-018's tests cover it.
- **FR-020**: The feature MUST be verified live on the real local system, with the same data volumes before and after. The drill MUST show, before and after the change:
  - an approved refund whose execution is interrupted after the order change and then repeated. Before, it is recorded as failed while the order is refunded; after, it is recorded as executed;
  - an approved cancellation whose stock release gets no answer in time. Before, it is recorded as a clean failure with no signal; after, its outcome is `RequiresReconciliation`, with the error log and the metric;
  - a reversal for a change that was never made, sent with the workflow orchestrator's own credential (since feature 028, the only one permitted to send it). Before, it is applied; after, it is refused and changes nothing;
  - a workflow step that fails outright. Before, its message keeps coming back and the bus logs a refusal each time; after, the message is set aside and nothing is refused;
  - the normal approval path.
- **FR-021**: The outcomes, the operator signal and the reconciliation procedure MUST be documented where operators look (README.md and CLAUDE.md). The procedure MUST cover each reason the feature can record.

### Key Entities

- **Approved action**: a refund or a cancellation, approved by someone other than its requester. Its reference identifies it to the approver and on every leg.
- **Leg**: one step of executing an approved action in one service: the order change, the stock release, or the reversal of the order change.
- **Leg record**: what a service did for one leg. It holds the action's reference, the kind of leg, the order (or the stock lines), the state before and after the change, and the answer given. It lives as long as the change it describes (in memory, per ACC-1), so that a repeat is answered from it and a reversal undoes exactly what it describes.
- **Execution outcome**: `Executed`, `Failed` (a clean failure), `FailedAndCompensated` (failed and reverted) or `RequiresReconciliation`. Each comes with a description of what is known, and `RequiresReconciliation` with one of FR-009's five reasons.
- **Reconciliation item**: an action whose outcome is `RequiresReconciliation`, found from the durable record with its reason.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In automated tests, every leg of an approved refund and cancellation is delivered two and three times, including after a lost answer. In 100% of cases the order and the stock end as after one delivery, and the recorded outcome, the approval answer and the notification match one uninterrupted run.
- **SC-002**: In the live drill after the change:
  - an approved refund that is interrupted after its order change and then repeated is recorded as executed. Before the change, it was recorded as failed while the order was refunded;
  - an approved cancellation whose stock release got no answer is recorded as `RequiresReconciliation`, with one error log and one metric increment. Before, it was recorded as a clean failure with no signal.
- **SC-003**: Across the automated tests' failed, refused and unconfirmed reversal cases, no answer, record or notification claims a reversal that was not confirmed (zero such claims). Each case yields exactly one error-level log and one metric increment.
- **SC-004**: Every reversal that does not match the change it names is refused and changes nothing, in the automated tests and in the live drill's case alike.
- **SC-005**: Across at least 100 concurrent runs of two incompatible actions on one order, the order changes once per run, and every recorded outcome matches the order's final state.
- **SC-006**: An operator lists every action whose outcome is `RequiresReconciliation` with one documented query, and every action executing for more than two minutes with a second. The procedure covers every reason the feature can record.
- **SC-007**: All existing automated tests pass, changed only where they asserted an outcome this feature corrects. The approval endpoint answers within its existing timeout in the worst case, and continuous integration needs no new secret.
- **SC-008**: No new log, metric, record field or drill output contains a requester's or decider's identity, a token or a credential.
- **SC-009**: In the real-bus tests and the live drill, when a workflow step fails outright:
  - its message is set aside once its retries are spent;
  - the bus logs no refusal for it;
  - approvals queued behind it each execute once, within the approval endpoint's timeout.

  In the real-bus tests, a request whose handler fails returns its failure to its caller within five seconds, not at its timeout.

## Assumptions

- **In-memory domain services (ACC-1).** Leg records live in the same process memory as the changes they describe, so a restart loses both together. Making either durable is out of scope.
- **The action's reference is the key.** The workflow already carries the action's reference, the one the approver uses, on every leg. A leg is identified by that reference and the kind of leg, and no new identifier is exposed to callers.
- **The failed-message loop is fixed here, as its own slice (FR-013, Clarifications).** It is a regression from feature 028, and this feature's promise that a repeat reports the truth depends on it: otherwise one bad message still stalls every approval queued behind it. The fix changes feature 028's generated rights for the workflow orchestrator and the three domain services, and the workflow orchestrator's bus setup. The domain services need only the rights change.
- **An execution that never completes is out of scope.** An action whose execution step fails outright stays shown as executing, and FR-012's runbook query finds it. Its expiry needs a message scheduler, which is new technology, and REL-3's approval expiry needs the same decision, so it goes into a new register entry decided with REL-3 (Clarifications).
- **No reconciliation endpoint.** Reconciliation is by runbook and queries on the durable record (FR-012). An endpoint would need a new role and a "reconciled" transition (Clarifications).
- **Concurrent changes (User Story 4) are in scope.** Recognising a repeat needs the same indivisible check-and-apply (FR-004).
- **Pending actions on one order.** Two actions on one order may still both wait for approval at once. Refusing the second at request time would be a product decision, and is out of scope; FR-004 makes their execution safe instead.
- **Principle III.** The `RequiresReconciliation` outcome follows a human approval, so notifying it keeps feature 010's reading that every notification follows a human decision. No other notification is added.
- **Principle IV.** Changes still reach the domain services only over the bus, from the workflow. Nothing here adds a direct call.
- **Principle V (CLAUDE.md tension 5).** Any message type or outcome this feature adds is e-commerce-bound, and adds to the domain-bound surfaces tension 5 lists. The plan's Constitution Check names it.
- **Timeouts and retries.** The per-leg bound (5 s) and the approval endpoint's timeout (25 s) are unchanged, and QUA-3 stays open. Asking a timed-out leg again is now safe, but it is left to REL-1 and QUA-3 (Clarifications).
- **The register.** ISSUES.md is not edited in this feature's pull request. After merge, a plain-git branch marks REL-4, REL-5 and REL-11 fixed, and registers what this feature leaves out, among them an execution that never completes.
