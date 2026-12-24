# Feature Specification: Limits and Operations

**Feature Branch**: `043-limits-and-operations`

**Created**: 2026-12-24

**Status**: Draft (clarified 2026-12-24)

**Input**: User description: "Limits and operations (ISSUES.md SEC-7, REL-6, QUA-3, QUA-8, SEC-10), the last of four features that finish the accepted register entries. One caller can no longer use up the whole shared daily token budget. When a call to the AI model fails, the log, a metric and the health answer say so, without the provider's message, and approvals keep working. The timeouts of the services can be set, and a start with timeouts that do not fit together is refused. The daily token count gives no false warning at startup and does not lose its last updates in an orderly stop. Changing the identity provider has a written procedure and nobody can approve their own request through it."

## Context

ISSUES.md registers five gaps that matter once people other than the presenter use or operate the system:

- **SEC-7: one caller can use up everybody's budget.** All callers share 1,000,000 model tokens a day. One caller, within the limit of 10 chats a minute, can use them in about 20 minutes. Then everybody is refused until midnight UTC.
- **REL-6: nobody is told when the AI model fails.** Every chat then answers with an error, but the log has no entry for it, and the service reports itself healthy. This happened for real in feature 037.
- **QUA-3: timeouts are fixed in the code.** Several of them depend on each other: whoever waits must wait longer than the work can take. Only comments say so.
- **QUA-8: the daily count is not reliable at its edges.** A cold start can log a warning that the count is unreachable although it is not. And after a stop and start of the store, the day's count was once lower than before, by about 17,000 tokens.
- **SEC-10: a new identity provider makes everyone a stranger.** The system knows a caller by the provider and by the provider's name for the caller. After a change, the same person looks like another one and could approve a request that they made before it.

Reading the code for this spec, and the trials for the plan, added seven points:

- **One evaluation run is one caller.** The full evaluation used 368,946 tokens. A limit per caller below that would break it.
- **The timeouts that depend on each other are in two services.** The agent waits 25 seconds for an approval, and the orchestrator needs up to 15 for its three steps. Neither service can see the other's value.
- **There are eight fixed timeouts in the services now,** and two that matter in the evaluation tool. The register counted nine in all before the list of pending approvals was added.
- **Approvals do not need the AI model.** They must stay available when it fails, so a failing model must not take the service out of use.
- **A model that never answers is never reported.** The service would wait for several minutes, but callers hang up earlier, and that is not a failure.
- **The model can answer "failed".** Today the caller gets an empty answer that looks like a success.
- **With the store of the count down at the start,** the first chat waits up to 15 seconds.

Four terms are used throughout:

- the **shared budget** is the number of model tokens that all callers together may use in one UTC day;
- a caller's **share** is the most that one caller may use of it in one UTC day;
- a **model failure** is a chat that ends with an error because the call to the AI model was refused, got no answer, broke off, or was answered with "failed". A caller who hangs up is not one;
- two timeouts **fit together** if the one that waits is longer than the longest work it waits for.

## Clarifications

### Session 2026-12-24

- Q: How much of the shared budget may one caller use in a day? → A: Half of it, 500,000 tokens by default. The share follows the shared budget unless it has its own setting.
- Q: How does the health answer learn that the AI model fails? → A: From the results of real chats only. No test calls are sent to the provider.
- Q: How are timeouts checked that span the agent's service and the orchestrator? → A: Both services get the same settings for the orchestrator's steps, and each checks the relations at its start.
- Q: May somebody approve a request that was made under another login provider? → A: No. The system refuses, and a written procedure covers the change. The request can still be rejected, or it expires.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - One caller cannot lock out the others (Priority: P1)

A caller has used a lot today. Their next chat is refused with a clear message, while everybody else can go on.

**Why this priority**: It is the only gap through which one person can take the service away from all others.

**Independent Test**: With small limits, let one caller chat until refused. A second caller then chats, and the first one stays refused.

**Acceptance Scenarios**:

1. **Given** a caller who has used up their share, **When** they send a chat, **Then** it is refused before the model is called, and the answer says that their own share is used up and when they can go on.
2. **Given** the same moment, **When** another caller sends a chat, **Then** it is answered.
3. **Given** the shared budget is used up, **When** any caller sends a chat, **Then** it is refused as today, with the message about the shared budget.
4. **Given** two instances of the service, **When** one caller uses both, **Then** their use counts together.
5. **Given** the service is restarted, **When** a caller with a used-up share sends a chat on the same day, **Then** it is still refused.
6. **Given** a new UTC day, **When** the caller sends a chat, **Then** it is answered.
7. **Given** the shared count cannot be reached, **When** callers chat, **Then** each instance counts by itself, for each caller too, and no chat fails or waits longer because of it.
8. **Given** a caller with a used-up share, **When** they approve, reject, list pending approvals, or end a conversation, **Then** it works.

---

### User Story 2 - An operator learns that the AI model fails, and why (Priority: P1)

Chats start to fail. The operator sees it in the log and in a metric, with the kind of failure, and the health answer says that the service is only partly working. Approvals go on.

**Why this priority**: Today everything looks green while no chat works.

**Independent Test**: Put a stand-in in place of the model that refuses, does not answer, and breaks off. Compare the log, the metric and the health answer, then let it work again.

**Acceptance Scenarios**:

1. **Given** the model refuses a call, **When** the chat ends, **Then** the log has one entry with the kind of failure and the status code, and the metric counts one failure of this kind.
2. **Given** the model cannot be reached, or the answer breaks off, **When** the chat ends, **Then** the log and the metric name that kind.
3. **Given** the provider's error message quotes the prompt, **When** the failure is logged, **Then** no log entry of the service holds the prompt or that message.
4. **Given** the last calls to the model failed, **When** the health is asked for, **Then** it says that the service is only partly working, and still counts as ready, so that approvals stay reachable.
5. **Given** a call to the model succeeds again, **When** the health is asked for, **Then** it is fully healthy, and the log says once that the model works again.
6. **Given** a caller hangs up during a chat, **When** it ends, **Then** it is not counted as a model failure.
7. **Given** a model failure, **When** the caller gets the error, **Then** the answer is the same as today.

---

### User Story 3 - Timeouts can be set, and wrong ones are refused (Priority: P2)

An operator runs the services on slower machines and needs longer timeouts. They change settings, not code. If two values do not fit together, the service says so at the start and does not run with them.

**Why this priority**: Without it, every change needs a new build, and a wrong change shows only as answers that come too late.

**Independent Test**: Start the services with each value changed, with values out of range, and with values that do not fit together.

**Acceptance Scenarios**:

1. **Given** no timeout is set, **When** the services start, **Then** every timeout is as today.
2. **Given** a longer time for each step of an execution and a fitting time for the approval, **When** a step takes longer than today's limit but less than the new one, **Then** the approval is answered with the real outcome.
3. **Given** the approval waits for less than the execution can take, **When** the service starts, **Then** it refuses, names both settings, and says which must be longer.
4. **Given** a value that is not a number or out of its range, **When** the service starts, **Then** it refuses and names every wrong setting.
5. **Given** the evaluation tool and a slow model, **When** it is started with a longer time for one chat, **Then** it waits that long.

---

### User Story 4 - The daily count can be trusted (Priority: P2)

A warning about the count means that something is wrong. The count does not go back when the system is stopped and started.

**Why this priority**: A false warning teaches operators to ignore the real one, and a lost count lets more be spent than allowed.

**Independent Test**: Start the system ten times and look for the warning. Use some tokens, stop and start everything, and compare the count.

**Acceptance Scenarios**:

1. **Given** the store of the count works, **When** the system starts and the first chat arrives, **Then** no warning about the count is logged.
2. **Given** the store is really down at the start, **When** the first chat arrives, **Then** it is answered without a long wait, and the warning is logged.
3. **Given** tokens were used just before, **When** the whole system is stopped in the normal way and started again, **Then** the day's count is the same as before.
4. **Given** the store ends without warning, **When** it is back, **Then** at most the use of the last 2 seconds is missing, and an instance that kept running puts its own part back.

---

### User Story 5 - Changing the identity provider is safe (Priority: P3)

The operator moves the system to another identity provider. A written procedure says what to do and what callers will notice. Even if a step is left out, nobody can approve their own earlier request through the change of provider.

**Why this priority**: It happens rarely, but it can break the rule that somebody else must approve.

**Independent Test**: Request an action under one provider, switch, and try to approve it as the same person under the new one. Then follow the procedure from start to end.

**Acceptance Scenarios**:

1. **Given** an action requested under the old provider, **When** anybody approves it under the new one, **Then** it is refused, stays pending, and the answer says why.
2. **Given** the same action, **When** an approver rejects it, **Then** it is rejected.
3. **Given** the same action, **When** the list of pending approvals is asked for, **Then** it says that the action cannot be approved, and why.
4. **Given** an operator with only README.md, **When** they follow the procedure, **Then** no action that waited before the change is left waiting after it.
5. **Given** the same provider names its callers in a new way, **When** the operator follows the procedure, **Then** nothing is left waiting either. The system cannot notice this change by itself, and the procedure says so.

### Edge Cases

- **Several chats of one caller at once.** Each is checked before it starts, so a caller can go over their share by the chats that are already running, as with the shared budget today.
- **A share larger than the shared budget.** It has no effect. It is refused at the start, so that nobody believes in it.
- **An installation with a smaller shared budget than the default.** It must start without a new setting.
- **Many different callers in one day.** The count per caller must not slow down a chat, and it is gone two days later.
- **The caller's name in the count.** The store holds a digest, neither name nor identity.
- **A failure that has nothing to do with the model,** such as the store of the conversations: it is not counted as a model failure.
- **A model that fails only sometimes.** One failed chat is logged and counted. The health follows the latest calls.
- **A prompt that the provider refuses,** for example because of its content. It is logged and counted, but it says nothing about the model, so the health stays as it is.
- **No chat for a long time after a failure.** Nobody knows whether the model works again. The health must not stay "partly working" forever because of one old failure.
- **Changing a step's timeout in only one of the two services.** In production each service gets its settings separately, so one can check against an outdated value. README.md says that both need the same values.
- **Timeouts and the limit of an execution.** The limit after which an execution counts as unconfirmed must stay above the longest execution. Repeats after a broken message come on top, and README.md says how much room they need: a stricter check would stop installations that work today.
- **A pending action from before callers were known.** It is refused for approval as today.
- **Two providers accepted at once.** This is possible today. Requester and approver must then come from the same one.

## Requirements *(mandatory)*

### Functional Requirements

**A share for each caller**

- **FR-001**: Each caller MUST have a share of the shared budget for one UTC day. A chat of a caller who has used it up MUST be refused before any call to the model, with the same status as the other cost limits and with the time until the next day.
- **FR-002**: The share MUST be adjustable. Without a setting it is half of the shared budget, whatever that is set to: 500,000 tokens by default.
- **FR-003**: The refusal MUST say that the caller's own share is used up, and MUST be different from the one for the shared budget. The log and the metric MUST tell the two apart.
- **FR-004**: The shared budget MUST stay as the upper limit for all callers together.
- **FR-005**: The use of a caller MUST be counted across instances and restarts, and MUST include failed and cancelled chats, by the same rules as the shared count.
- **FR-006**: If the shared count cannot be reached, each instance MUST go on counting by itself, for each caller too. No chat may fail or wait noticeably longer because of it.
- **FR-007**: The store, the log and the metrics MUST NOT hold a caller's name or identity. The store may hold a digest of it. Counts per caller MUST be gone after two days.
- **FR-008**: Approving, rejecting, listing pending approvals and ending a conversation MUST NOT be limited by the share.

**Model failures**

- **FR-009**: Each model failure MUST be logged once, with its kind (refused, refused because of the prompt, unreachable, no answer in time, broken off, failed), the status code if there is one, and the token of the conversation that other log lines use.
- **FR-010**: Each model failure MUST be counted in a metric by its kind.
- **FR-011**: No log entry of the service and none of the new signals may hold the prompt, the answer, the provider's message, its address or a key. The platform's standard metric and trace of outgoing web requests name the provider's server, as today, and stay.
- **FR-012**: The health answer MUST say that the service is only partly working while the model fails, and MUST still count as ready. It MUST learn this from the results of real chats only: neither asking for the health nor anything else may send a test call to the provider.
- **FR-013**: When a call succeeds after a failure, the health MUST be full again at once, and the log MUST say once that the model works again, however long ago the failure was. Without any new chat, an old failure MUST stop counting for the health after 5 minutes. A refusal because of the prompt MUST NOT change the health.
- **FR-014**: What a caller gets after a model failure MUST NOT change, with one exception: an answer that the model itself marks as failed MUST give the same error as every other failure, not an empty answer. A caller who hangs up MUST NOT be counted as a failure.
- **FR-028**: One call to the model MUST end after an adjustable time, 45 seconds by default. That is a model failure, and it MUST name a refusal as the reason if the service was only waiting to try again.

**Timeouts**

- **FR-015**: Each of the eight fixed timeouts in the services MUST be adjustable by a setting: five in the agent's service (the request for an investigation, the request for an action, approving, rejecting, listing) and three in the orchestrator (one source of an investigation, the check of a request, one step of an execution). Without a setting, each MUST be as today.
- **FR-016**: The services MUST refuse to start with a value outside its range, and MUST name every wrong setting.
- **FR-017**: The services MUST refuse to start if timeouts do not fit together, and MUST name the settings and the relation. This includes the relations to the limits after which the orchestrator ends an investigation, a check or an execution, and relations between the two services: both get the same settings for the orchestrator's steps, and each checks at its start. In the local setup, setting a value once MUST reach both.
- **FR-018**: The time that the evaluation tool waits for one chat MUST be adjustable when it is started.

**The daily count**

- **FR-019**: A start with a working store MUST NOT log that the count is unreachable. A store that is really down MUST still be reported, and MUST NOT hold up the start. A chat may wait for it at most 1.5 seconds before its first call to the model, and 3 seconds in total.
- **FR-020**: An orderly stop of the whole system MUST NOT lose any counted use. After a sudden end of the store, at most the use of the last 2 seconds may be missing.
- **FR-021**: An instance that kept running MUST put its own count back after the store has lost it, for the shared count and for each caller.

**Changing the identity provider**

- **FR-022**: An action whose requester comes from another provider than the approver MUST NOT be approved. It MUST stay pending, the answer and the list MUST say why, and it can still be rejected.
- **FR-023**: README.md MUST hold a procedure for changing the provider or the way it names its callers: what to do before, during and after, what callers notice, and which case the system cannot notice by itself.

**Compatibility, verification and documentation**

- **FR-024**: An existing installation MUST start with the new version without any new setting, and its counts of the day, conversations and pending actions MUST go on. It MUST be possible to go back to the previous version.
- **FR-025**: The full evaluation MUST still run within one caller's share with the default settings.
- **FR-026**: Stories 1, 2, 4 and 5 MUST be verified with the real system, before and after the change, with a stand-in for the model, so that no paid tokens are needed.
- **FR-027**: README.md and CLAUDE.md MUST name the new settings with default and range, the signals of a model failure and what to do about them, and the procedure of FR-023.

### Key Entities

- **Caller's daily use**: the tokens one caller has used in one UTC day, known only by a digest of the caller.
- **State of the model**: works or fails, as the latest chats have shown, with the kind and the time of the last failure.
- **Timeout setting**: a limit in one service, its range, and the settings that it must fit together with.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A caller who sends chats without a break can use at most their share and the chats already running. A second caller's chats are answered the whole time, 100% of them.
- **SC-002**: For each kind of model failure, an operator can name the kind from the log alone, within one minute after the first failed chat.
- **SC-003**: While the model fails, 100% of the approvals, rejections and lists work, and the service is never taken out of use.
- **SC-004**: No prompt, provider message, name or key is found in the log after a test in which the provider's message quotes the prompt.
- **SC-005**: Each of the eight timeouts can be changed without a new build, and each pair that does not fit together is refused at the start with both settings named.
- **SC-006**: Ten starts of the system with a working store log no warning about the count.
- **SC-007**: After an orderly stop and start of the whole system, the day's count is exactly the same, three times out of three.
- **SC-008**: Nobody can approve an action that was requested under another provider, and the procedure leaves no action waiting.
- **SC-009**: The checks for the new share add no wait that a caller could notice: a chat's time to its first model call grows by less than 50 milliseconds.

## Assumptions

- **One full evaluation a day fits in a share** (about 369,000 of 500,000 tokens). For a second one on the same day, the operator sets a larger share.
- **An outage without any chat stays unnoticed** until the next chat. That is accepted, because nobody is affected before it.
- **The register's proposals are followed** where nothing else is said.
- **The share is checked at the start of a chat.** Stopping a running chat would waste what it has already cost.
- **The lost count was explained by a trial.** The store is stopped by force and saved only once a minute (research.md, D3).
- **A call to the model of more than 45 seconds** succeeds today and ends with an error after this change, unless the setting is longer. The longest whole chat measured so far took 8.6 seconds.
- **The two waits of the evaluation tool that remain fixed,** the short test whether the service answers and the wait after a refusal, affect nobody's work.
- **Constitution.** The health answer keeps the service ready, and the new signals serve Principle VI. The refusal in FR-022 strengthens Principle III. No domain concept enters shared code (Principle V).
- **Out of scope:**
  - different shares for different callers, and a page that shows a caller their use;
  - another model as a replacement when the first one fails, and repeated calls to it (REL-1 stays accepted);
  - moving conversations or pending actions to a new identity;
  - alerts themselves: the log and the metric are what an alert would watch;
  - the settings of a store in production, which README.md describes.
- **The register.** ISSUES.md is not edited in this feature's pull request. After the merge, a plain-git branch marks SEC-7, REL-6, QUA-3, QUA-8 and SEC-10 as fixed.
