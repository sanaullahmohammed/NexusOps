# Feature Specification: Approval Lifecycle

**Feature Branch**: `032-approval-lifecycle`

**Created**: 2026-12-23

**Status**: Draft (clarified 2026-12-23)

**Input**: User description: "Approval lifecycle (ISSUES.md REL-3, REL-12, QUA-9, QUA-11), the last code feature. Pending approvals expire after a configurable window (default 24 hours) and end in a distinct expired outcome; the approval gate enforces the deadline itself; a late approve or reject of an expired action is told it expired. An approved action whose execution never reports back is bounded (default 120 seconds) and ends as requiring reconciliation with a new reason, never re-executed; a real result that arrives later corrects that record once. An action stuck in validation is ended too. Approvers can list what is waiting: GET /api/approvals?status=pending under the approver policy, with reference, action, order, amount, requester display name, age, expiry, and a flag for actions the caller cannot approve. A rejection reason (up to 500 characters) is stored beside the decider and included in the rejection notification. Use the design spike's recommendations (_handoff/032-spike.md, corrected by _handoff/032-spike-review.md) as the defaults, and leave the five open user decisions for /speckit-clarify."

## Context

A refund or a cancellation that someone requests in chat is called an **action** here. It goes through three stages in the workflow orchestrator before it ends:

1. **Validation.** The orchestrator checks that the order exists.
2. **Waiting for approval.** An approver, who must be someone other than the requester, approves or rejects the action.
3. **Execution.** After an approval, the orchestrator changes the order and, for a cancellation, releases its stock. Feature 030 made the outcome of this stage truthful.

When an action that reached an approver ends, its outcome is recorded and a notification goes to operations.

ISSUES.md registers four gaps in this lifecycle:

- **REL-3: an undecided action waits forever.** It stays approvable for the life of the database, and nothing reports how many are waiting or for how long.
- **REL-12: an execution that never reports back is never ended.** The approver gets a timeout. Nobody is alerted, and the order may or may not have changed.
- **QUA-9: an approver cannot see what is waiting.** They can decide an action only if its requester passes on the reference.
- **QUA-11: a rejection's reason is accepted and dropped.** Nobody can later see why an action was rejected.

A design spike checked these against the real workflow code, with a real database and message broker. It confirmed all four, and added two findings:

- **Validation can last forever too.** This is not registered. The requester is told that the request timed out, gets no reference, and the action stays in validation.
- **A crash at the wrong moment loses an execution for good.** Suppose the orchestrator crashes after it saves an approval but before it sends the execution message, and stays down for more than 25 seconds. The message is then never sent, at that start or any later one. Nothing was executed and nothing will be, while the action is shown as executing. REL-12 names only lost and set-aside messages as causes.

The spike also ran a prototype of this feature. In 200 approvals that met their action's expiry, each action ended with exactly one outcome and one notification. Actions that were already stuck before the upgrade ended as intended, and so did those caught in restarts and crashes.

The spike's findings become this feature's `research.md`. The requirements below say what must hold, not how.

Four terms are used throughout:

- the **approval window** is how long an action may wait for a decision;
- the **deadline** is the moment that window closes;
- the **execution limit** is how long an approved action may go without reporting back;
- the **validation limit** is the same for validation.

## Clarifications

### Session 2026-12-23

- Q: Should an expiry send a notification, although no human decision comes before it? → A: Yes, one per expiry, to operations. Principle III is amended in this feature, as a minor version (2.1.0), to allow a notification that only reports that a requested action ended without being executed.
- Q: What happens to a real result that arrives after an action was recorded as unconfirmed at the execution limit? → A: It corrects the record once. The correction is logged, and a second notification carries the real outcome. Every other recorded outcome stays final, as feature 030 decided.
- Q: What does the pending list show about a request, beyond the order, the amount and the times? → A: The requester's display name and the reason the request gave, both to approvers only. No other identifier of the requester is shown, and neither is logged.
- Q: Where does a rejection reason go, and how is it sent? → A: Into the record and into the rejection's notification, which the notification service logs. Approvers keep sending it in the request's address, as the `reason` query parameter that feature 006's contract describes.
- Q: How long may an action wait for a decision by default? → A: 24 hours. The window is a setting, so a deployment can choose another.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - An undecided action expires (Priority: P1)

A refund is requested, and nobody decides it. When its approval window closes, the action ends as expired. Nothing is executed, and operations gets a notification that says so. An approver who comes across the reference a week later and approves it is told that it expired and has to be requested again. The refund does not run.

**Why this priority**: Today that late approval executes. A request made under last month's circumstances can still move money, and undecided actions pile up unseen (REL-3).

**Independent Test**: Request an action, let its window close, and check the action's record, the order and the notification. Then approve it, and check the answer and the order again.

**Acceptance Scenarios**:

1. **Given** an action waiting for approval, **When** its window closes with no decision, **Then** it ends as expired within one minute, nothing is executed, no decider is recorded, and one notification says that it expired without a decision.
2. **Given** an expired action, **When** an approver approves or rejects it, **Then** they are told that it expired, when its window closed, that nothing was executed, and that it has to be requested again. The record does not change, and no further notification is sent.
3. **Given** an action whose window has closed but whose expiry is not recorded yet, **When** an approver approves or rejects it, **Then** the decision does not take effect, the action ends as expired, and the approver is told so.
4. **Given** an approval that arrives at the moment the window closes, **When** both are processed, **Then** exactly one takes effect, and the approver's answer, the record and the notification agree.
5. **Given** an action that was approved or rejected in time, **When** its deadline passes, **Then** nothing about it changes.
6. **Given** the orchestrator is down when an action's deadline passes, **When** it starts again, **Then** the action ends as expired within one minute.
7. **Given** an action that was already waiting before the upgrade, with or without a recorded requester, **When** it is older than the approval window, **Then** it ends as expired in the same way after the upgrade.

---

### User Story 2 - An action the workflow lost track of ends honestly (Priority: P1)

An approver approves a cancellation, and its execution never reports back: a message was lost, or the orchestrator crashed at the wrong moment. Once the execution limit has passed, the action ends as `RequiresReconciliation`, with a reason that says exactly this. Operators are alerted, and the runbook tells them what to check. Nothing is executed a second time. If the real result does arrive later, the record takes it.

**Why this priority**: The order may or may not have changed, and today nobody is told (REL-12). Feature 030 promised that an outcome the workflow cannot confirm is reported as exactly that, and this is the case it left out.

**Independent Test**: Approve an action whose execution message is taken away. After the limit, check the record, the alert and the notification, and that nothing was executed. Then deliver a real result, and check that the record takes it once.

**Acceptance Scenarios**:

1. **Given** an approved action whose execution message was lost, **When** the execution limit passes, **Then** the action ends as `RequiresReconciliation` with the new reason, one error log, one metric increment and one notification, and it is not executed again.
2. **Given** the orchestrator crashed after it saved an approval but before it sent the execution message, and stayed down until that message could no longer be sent, **When** it starts again, **Then** the action ends in the same way within the execution limit plus one minute.
3. **Given** an execution message that waited out an outage longer than the execution limit, **When** the orchestrator starts again, **Then** the execution runs, its real outcome is recorded, and no alert is raised.
4. **Given** an action recorded as unconfirmed, **When** the real result arrives, **Then** the record takes the real outcome, the correction is logged, and one more notification carries it. Any further result changes nothing.
5. **Given** an action recorded as unconfirmed, **When** an approver approves or rejects it again, **Then** they are told that it was already decided, with its recorded outcome and description.
6. **Given** an action whose validation never reports back, **When** the validation limit passes, **Then** the action ends as failed, a warning is logged, and no notification is sent. A validation result that arrives later changes nothing.
7. **Given** an action that has been executing since before the upgrade, **When** the orchestrator starts after it, **Then** the action ends in the same way within the execution limit plus one minute.

---

### User Story 3 - An approver sees what is waiting (Priority: P2)

An approver asks for the pending actions and gets the oldest first: what is asked for and why, on which order, for how much, by whom, since when and until when. Their own request is marked as one they cannot approve. They pick another action and approve it by its reference, without anyone having to send it to them.

**Why this priority**: Since feature 025 the approver is always someone other than the requester, so every action depends on a hand-off that nothing supports (QUA-9). With an expiry, a reference that is never passed on also has a cost: the request lapses.

**Independent Test**: Request actions as two different callers, list the pending actions as one of them, and check each item. Then approve one of the listed actions by the reference in the list.

**Acceptance Scenarios**:

1. **Given** several actions waiting for approval, **When** an approver lists them, **Then** each is shown with the details in FR-016, oldest first.
2. **Given** a waiting action that the caller requested, and one with no recorded requester, **When** the caller lists the pending actions, **Then** both are listed, each marked as one the caller cannot approve, with the reason.
3. **Given** actions that are being validated, executing, ended, or past their deadline, **When** an approver lists the pending actions, **Then** none of them is listed.
4. **Given** more waiting actions than one answer holds, **When** an approver lists them, **Then** they get the oldest ones and the total number waiting.
5. **Given** no waiting action, **When** an approver lists them, **Then** they get an empty list and a total of zero.
6. **Given** the orchestrator does not answer in time, **When** an approver lists the pending actions, **Then** they are told that the list could not be read and that it is safe to retry. They do not get an empty list.
7. **Given** a caller who is not signed in or lacks the approver role, **When** they ask for the list, **Then** they are refused in the same way as for an approval.

---

### User Story 4 - A rejection keeps its reason (Priority: P3)

An approver rejects a refund and says why. The reason is stored with the action, beside who decided it, and operations sees it in the notification.

**Why this priority**: The approver is led to believe that the reason was recorded (QUA-11). It is the smallest of the four gaps, and it touches the same record and endpoints.

**Independent Test**: Reject an action with a reason, and check the record and the notification.

**Acceptance Scenarios**:

1. **Given** a waiting action, **When** an approver rejects it with a reason, **Then** the reason is stored word for word beside the decider, and the notification includes it.
2. **Given** a waiting action, **When** an approver rejects it with a reason longer than 500 characters, **Then** the request is refused, the answer names the limit, and the action is still waiting.
3. **Given** a waiting action, **When** an approver rejects it with no reason or a blank one, **Then** it is rejected as today, and no reason is stored.
4. **Given** an action that is already decided or has expired, **When** an approver rejects it with a reason, **Then** the answer is the same as without one, and the recorded reason does not change.

---

### Edge Cases

- **A decision sent just before the deadline but handled just after it.** The deadline is checked when the orchestrator handles the decision, so this one is too late, and the approver is told that the action expired.
- **The first start after the upgrade.** Every waiting action older than the approval window expires at that start, each with its own notification. An operator who wants to keep them sets a longer window before the upgrade (FR-036).
- **The window is changed while actions are waiting.** Each action keeps the deadline it was given (FR-001).
- **An orchestrator that keeps restarting.** Each start gives an executing action the full execution limit again (FR-008), so an orchestrator that never stays up that long never ends it. The restarts are the problem to fix, and the runbook says so.
- **More than one orchestrator.** Each action still ends once, with one notification (FR-027).
- **The orchestrator's clock is wrong, or two orchestrators' clocks differ.** An error that stays the same does no harm, because the same clock sets a deadline and checks it. A clock that is corrected in between, or that differs from the other orchestrator's, moves the end of an action by the same amount, earlier or later. Exactly one end still takes effect. The clocks are expected to be synchronised.
- **A very large backlog.** One check ends at most 500 actions, so that approvals are not held up. At the default interval, a backlog of more than 2,000 overdue actions takes longer than a minute, oldest first. This can happen at the first start after the upgrade.
- **A crash between saving an end and sending its notification.** The notification goes out once the orchestrator is back. If the outage also outlasts the life of the message that caused the end (one hour for the periodic check's, 25 seconds for an approval's, 5 seconds for a rejection's), that one notification is lost. The record is right either way.
- **The database or the bus is unavailable when a deadline passes.** The action ends once they are back. Until then the approval gate still refuses a late decision (FR-003).
- **A request that timed out in chat but was validated after all.** The requester was told that it timed out and has no reference. The action waits for approval all the same, and now it appears in the list. If the requester asked again, the approver sees both. If both are approved, only one can change the order, because feature 030 refuses the second.
- **A request repeated after an unconfirmed execution.** An operator finds the order unchanged and has the action requested again. If the first execution runs after all, only one of the two changes the order, and each action records what really happened to it.
- **A requester rejects their own action.** This stays allowed, with or without a reason (feature 025).
- **A listed action is decided or expires before the approver acts on it.** The approver gets the usual answer: already decided, or expired.
- **A reason that contains line breaks or markup.** It is stored and passed on as text. It cannot start a new log line or change the shape of one.

## Requirements *(mandatory)*

### Functional Requirements

**An undecided action expires (REL-3)**

- **FR-001**: Every action MUST get a deadline when it starts waiting for approval: that moment plus the approval window. The window is configurable and defaults to 24 hours (Clarifications). Changing it MUST NOT move the deadline of an action that already has one.
- **FR-002**: An action with no decision by its deadline MUST end as `Expired`, an outcome distinct from rejected and failed. Nothing is executed and no decider is recorded. The action MUST end within one minute of its deadline or, if the orchestrator was down at that moment, within one minute of its next start. The edge cases name the exceptions: a very large backlog, and a database or bus that is unavailable.
- **FR-003**: Once an action's deadline has passed, no decision on it may take effect, even while its expiry is not recorded yet. The orchestrator MUST check the deadline when it handles a decision, before any other refusal. If the deadline has passed, the action MUST end as `Expired` at that moment.
- **FR-004**: When a decision and the expiry meet, exactly one of them MUST take effect. The expiry never undoes a decision that was accepted in time, and an expired action is never executed. The answer to the decider, the record and the notification MUST agree.
- **FR-005**: An approval or a rejection of an expired action MUST be answered with the status `Expired`. This is a normal answer, as `AlreadyDecided` is, and not an error. Its description MUST say when the window closed, that nothing was executed, and that the action has to be requested again.
- **FR-006**: An expiry MUST send one notification, which says that the action expired without a decision and that nothing was executed. No human decision comes before it, so this feature MUST also amend Principle III of the constitution, as version 2.1.0, to allow a notification that only reports that a requested action ended without being executed. The amendment MUST NOT allow anything else: every other notification still follows a human decision (Clarifications).
- **FR-007**: An action that was already waiting at the upgrade MUST expire by the same rule, with its window counted from when it was requested. This includes actions with no recorded requester.

**An action the workflow lost track of ends honestly (REL-12)**

- **FR-008**: An approved action whose execution has not reported back within the execution limit MUST end as `RequiresReconciliation`, with a new reason for exactly this case. The limit is configurable, defaults to 120 seconds and counts from the approval. If the orchestrator starts in the meantime, the action MUST get the full limit again from that start, so that an execution which waited out an outage is not reported as unconfirmed just before it runs.
- **FR-009**: The description of that outcome MUST say that the execution did not report back, that none, some or all of the change may have been made, and what to check: the order and, for a cancellation, the stock. Feature 030's error log, metric, notification and runbook MUST cover the new reason as they cover the existing five.
- **FR-010**: The orchestrator MUST NOT execute an action again because its limit has passed.
- **FR-011**: The default execution limit MUST be longer than the longest that one execution can take, its retries included (about 76 seconds). A configured limit MUST be refused at start if it is not longer than the approval endpoint's timeout (25 seconds). Otherwise an action could be called unconfirmed while its approver is still waiting for the answer.
- **FR-012**: The first real result that arrives for an action recorded as unconfirmed under FR-008 MUST replace that record once: its outcome, its description and its reason. The correction MUST be logged, and one more notification MUST carry the real outcome. If the real result itself requires reconciliation, it MUST be signalled like any other such outcome. Every further result changes nothing, as today. This is the one exception to feature 030's rule that the first recorded outcome stands (030's FR-013; Clarifications).
- **FR-013**: When the execution limit passes, nothing is sent to the approver, whose own request ended long before. A later approval or rejection MUST get the recorded outcome and description, as for any action that is already decided.
- **FR-014**: An action whose validation has not reported back within the validation limit MUST end as failed. The limit is configurable, defaults to 30 seconds and counts from the request. The end is logged as a warning and sends no notification, because nobody had been asked to decide the action. A validation result that arrives later MUST change nothing, and MUST NOT be treated as a failed message.

**An approver sees what is waiting (QUA-9)**

- **FR-015**: A caller with the approver role MUST be able to list the actions waiting for approval, with `GET /api/approvals?status=pending`. The AI agent MUST NOT be able to call it, and so cannot learn references or names from it.
- **FR-016**: Each item in the list MUST give:
  - the action's reference, its kind (refund or cancellation), the order and the amount;
  - when it was requested and when it expires;
  - the requester's display name, if one is recorded, and the reason the request gave, if any (Clarifications);
  - whether the caller can approve it and, if not, why: the caller requested it, or it has no recorded requester.
- **FR-017**: The list MUST contain only actions that can still be decided. An action past its deadline MUST NOT be listed, even while its expiry is not recorded yet.
- **FR-018**: The list MUST be ordered by the time of the request, oldest first. One answer holds at most 50 items and always gives the total number waiting, so that a cut-off list cannot be mistaken for a complete one.
- **FR-019**: If the orchestrator does not answer within 5 seconds, the limit a rejection has today, the caller MUST be told that the list could not be read and that retrying is safe. An unanswered request MUST NOT look like an empty list. A request with a missing or unsupported status MUST be refused, and the answer MUST name the supported one.
- **FR-020**: Apart from the display name, nothing that identifies the requester may leave the orchestrator. Whether the caller can approve an item MUST be decided there, by the same comparison the approval gate uses.

**A rejection keeps its reason (QUA-11)**

- **FR-021**: A reason given with a rejection MUST be stored with the action, beside the decider and word for word. A reason stays optional, a blank one counts as none, and an approver sends it as today (Clarifications).
- **FR-022**: A rejection whose reason is longer than 500 characters MUST be refused, with an answer that names the limit, and MUST leave the action as it was. A reason MUST NOT be shortened silently. A reason that contains a NUL character MUST be refused in the same way, because the database cannot store one.
- **FR-023**: The notification of a rejection MUST include the reason, if one was given, as feature 006's contract says (Clarifications).
- **FR-024**: Only the rejection that takes effect may store a reason. A reason sent for an action that is already decided or has expired changes nothing.

**Signals and settings**

- **FR-025**: Metrics MUST show how many actions are waiting for approval, how long the oldest of them has been waiting, and how many have expired.
- **FR-026**: Every expiry, every action ended by the validation limit and every correction under FR-012 MUST be logged with the action's reference.
- **FR-027**: The watch over deadlines MUST recover by itself. If the database or the bus is unavailable for a while, the failure MUST be logged, the orchestrator MUST keep running, and overdue actions MUST end once the dependency is back. With more than one orchestrator running, each action MUST still end once.
- **FR-028**: The approval window, the two limits and how often deadlines are checked MUST be configurable, and MUST be checked when the orchestrator starts. An invalid value MUST stop the start, and the error MUST name the setting.
- **FR-029**: No log, metric or notification that this feature adds may carry a requester's or a decider's identity, a token or a credential. The display name in the list (FR-016) is the only place where this feature shows one. The reason a request gave is free text from the chat and can name people, so this feature shows it in the list only, and never logs it. The text of a rejection reason is the approver's own, and is passed on as given.

**What must not change**

- **FR-030**: Every existing flow MUST work as today for an action that is decided in time:
  - refund and cancellation requests;
  - approval and rejection, including feature 025's refusals of a self-approval and of an unknown requester;
  - feature 030's outcomes, reasons and signals;
  - the investigation workflow.
- **FR-031**: Feature 028's bus rights MUST stay least-privilege. Every message type this feature adds MUST have exactly one permitted publisher in the bus declaration, and no participant may gain a right that it does not need.
- **FR-032**: An action that is in any stage when the upgrade happens MUST end by the rules above. The plan MUST say whether old and new versions work together during a rolling upgrade, in which order to deploy them if they do not, and what a rollback does to actions that have already expired.

**Verification**

- **FR-033**: Automated tests that need no bus MUST cover:
  - each limit for an action that is not due, that is due, and that has already ended;
  - an approval and a rejection after the deadline but before the expiry is recorded, including by the requester and for an action with no recorded requester;
  - the answer to a decision on an expired action;
  - the outcome, the exact description and the signals at the execution limit, and the fresh limit after a start;
  - a late real result of each outcome, and a second one;
  - a late validation result;
  - the list: its order, its cap and total, an action past its deadline, both reasons why a caller cannot approve, an empty list, a refused request and an unanswered one;
  - the rejection reason: stored, blank, too long, sent for a decided action, and in the notification;
  - the checks on the settings.
- **FR-034**: The end-to-end tests over the real bus MUST include at least:
  - one action that expires, with one notification;
  - at least 100 approvals that each arrive as their action's deadline passes;
  - one executing action with no message left, which ends as `RequiresReconciliation`;
  - the list, with both reasons why a caller cannot approve;
  - one rejection with a reason.

  The bus MUST refuse nothing in any of them.
- **FR-035**: The feature MUST be verified live on the real local system, with the same data volumes before and after. The drill MUST show, before and after the change:
  - an action whose window has closed. Before, an approval executes it; after, the approval is answered `Expired` and nothing is executed;
  - the action that feature 030's drill left executing on 2026-12-23. Before, it stays executing; after, it ends as `RequiresReconciliation`, with the error log and the metric;
  - the list. Before, there is none; after, an approver finds and decides an action with it alone;
  - a rejection with a reason. Before, the reason is stored nowhere; after, it is in the record and the notification;
  - the normal approval path.
- **FR-036**: The documentation MUST be updated where operators look (README.md and CLAUDE.md):
  - the new outcome, the limits and their settings, and the list;
  - the runbook: the new reason, the correction that can still follow it, so that an operator reads the record again before changing anything (FR-012), and what it now means if an action is still executing after its limit;
  - what the first start after the upgrade does to old actions, and how to keep them with a longer window;
  - that a rejection reason is logged with its notification and is part of the request's address, so it should hold nothing confidential;
  - every place that says a notification always follows a human decision. The notification of an expiry does not (FR-006).

### Key Entities

- **Action**: a requested refund or cancellation. Its reference identifies it to approvers and operators. It is being validated, waiting for approval or executing, or it has ended. This feature adds to its record the deadline and the rejection reason.
- **Deadline**: the moment an action's approval window closes. It is fixed when the action starts waiting, and shown in the list.
- **Outcome**: how an action ended. This feature adds `Expired`, which means that nobody decided in time and nothing was executed.
- **Reconciliation reason**: why the workflow cannot confirm what an execution did. This feature adds a sixth reason to feature 030's five: the execution never reported back.
- **Pending item**: one entry in the list of waiting actions, as FR-016 describes it. It is made for one caller, because it says whether that caller can approve the action.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In the automated tests and the live drill, every action that is left undecided ends as `Expired` within one minute of its deadline, and none of them is executed, not even by an approval that arrives before the expiry is recorded.
- **SC-002**: Across at least 100 approvals that arrive as their action's deadline passes, each action ends with exactly one outcome and one notification, and the approver's answer matches the record every time.
- **SC-003**: While the orchestrator is running, no action stays in validation, in waiting or in execution for longer than its limit plus one minute, except in a very large backlog or while the database or the bus is unavailable (Edge Cases). In the live drill, the action left executing since 2026-12-23 ends as `RequiresReconciliation` within three minutes of the first start, with one error log and one metric increment.
- **SC-004**: An approver who is only signed in, and has been given no reference, finds a waiting action and decides it without anyone's help and without access to the database.
- **SC-005**: In the automated tests, no failed, unanswered or cut-off list can be read as "nothing is waiting" or as complete.
- **SC-006**: Every reason given with a rejection that takes effect is found word for word in the record and in the notification. No reason over the limit changes anything.
- **SC-007**: An operator can tell how many actions are waiting, and how long the oldest has waited, without querying the database.
- **SC-008**: In the automated tests and the live drill, no log, metric or notification that this feature adds contains a requester's or a decider's name or identifier, a token or a credential, and the list identifies a requester by their display name only. The text of a rejection reason is the approver's own (FR-029), and is not counted here.
- **SC-009**: All existing automated tests pass, changed only where this feature changes a behaviour on purpose or where a test helper moved to be shared. Continuous integration needs no new secret, and the bus refuses nothing in this feature's real-bus tests or the live drill. The older tests that cause a refusal on purpose still do.

## Assumptions

**Settled after the spike (2026-12-23).**

- A late decision on an expired action gets a normal answer with the status `Expired` (FR-005), not an error.
- Actions stuck in validation are in scope (FR-014), although no register entry covers them.
- How deadlines are watched is for the plan. The spike recommends a periodic check in the orchestrator, because it needs no new technology and also reaches actions that are already stuck.

**Other assumptions.**

- **Who gets the notifications.** They go to operations, as today, not to the requester. The requester hears of a rejection or an expiry from operations or from an approver. A way to tell them directly is out of scope.
- **Who can read a rejection reason.** The notification service logs what it sends, so the reason is in that log. It is also part of the request's address, which a proxy in front of the service could log. The documentation tells approvers so (FR-036).
- **The clock.** Deadlines are set by and compared with the orchestrator's clock, which is expected to be synchronised (Edge Cases).
- **No rate limit on the list.** It is open to approvers only, like the approval endpoints, which have none. Feature 018's limits stay on the chat.
- **In-memory domain services (ACC-1).** After a domain service restarts, its orders and its record of changes are gone, so an operator who reconciles an action checks the state that exists now. This is unchanged.
- **Principles I and II.** The list is for approvers and is not a tool of the AI agent, so the agent's nine tools are unchanged.
- **Principle III.** Feature 006 requires a notification for every terminal outcome of an action that reached a human decision point (its FR-014), while Principle III lists notifications among the side effects that need a human decision. The amendment (FR-006) settles that for an expiry. It loosens a rule, so it is a minor version, and it ships in this feature's pull request with the code that relies on it.
- **Principle IV.** The list and every new step go over the bus. No service gets access to another's database.
- **Principle V.** Everything this feature adds is specific to order actions, so inside the core it belongs in the composition layer the principle names. The plan's Constitution Check confirms this.
- **Out of scope:**
  - sending a lost execution message again, or retrying a leg (REL-1). The action is reported, not repaired;
  - an endpoint to reconcile an action or mark it as reconciled;
  - reminders and escalation before a deadline, and a window per kind of action;
  - paging through the list, and listing actions in any other status;
  - an approvals user interface (ACC-2), and any new tool for the AI agent;
  - telling the requester in chat when their request will expire.
- **The register.** ISSUES.md is not edited in this feature's pull request. After the merge, a plain-git branch marks REL-3, REL-12, QUA-9 and QUA-11 as fixed, and records what this feature leaves out, among it that a lost execution is reported but not repaired.
