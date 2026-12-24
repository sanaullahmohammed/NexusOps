# Feature Specification: Notification Service

**Feature Branch**: `039-notification-service`

**Created**: 2026-12-24

**Status**: Draft (clarified 2026-12-24)

**Input**: User description: "Notification service (ISSUES.md REL-13, REL-14, QUA-5, QUA-14), the second of four features that finish the accepted register entries. A notification that cannot be read is kept for a person to look at, instead of being thrown away. The service recovers when the message broker cancels or refuses its consumer, and never stops without a sign. notification-service gets automated tests in CI (frontend stays out, it is a scaffold, ACC-2). Seed order ORD-0011 is corrected, and a test compares every seed order line with its product."

## Context

When a refund or cancellation ends, the system sends a notification: it was executed, rejected, failed, expired, or somebody has to check it by hand. The notification service receives it and writes a simulated email to its log.

ISSUES.md registers four gaps here:

- **REL-13: a notification that cannot be read is thrown away.** The log holds an error, but nothing says which action it was about.
- **REL-14: the service can stop without a sign, or crash.** If the broker cancels its subscription, it does nothing and still reports healthy. If the broker refuses a step while it connects, the process ends. Both were reproduced for the register.
- **QUA-5: the service has no tests.** Reading messages and reconnecting are only checked by hand.
- **QUA-14: one seed order contradicts its product.** ORD-0011 calls SKU-ELEC-005 a "Wireless Charging Pad" at 64.99. The product and inventory records say "Noise Cancelling Earbuds", at 179.99.

Reading the code for this spec added five points. The first, third and fifth were then seen on a temporary broker for the plan (research.md). Of the second, only the failing confirmation was seen. The fourth was only read in the code:

- **An incomplete notification counts as read.** If a field is missing or was renamed, the service logs "Simulated email: undefined" and confirms the notification as done. No error is logged. REL-13 names a changed message as the likely cause of an unreadable one, so this is the more likely way to lose it.
- **A lost connection can look like an unreadable notification.** If the connection breaks while a notification is confirmed, the service logs that it could not read it. A second error then leaves its message handling uncaught, which can end the process.
- **The error can quote the notification.** It may repeat a part of the text, which can hold what a person wrote as a reason.
- **A failed attempt to connect does not close its connection.** Today the crash of REL-14 hides this. Without the crash, each new attempt would add one.
- **After a lost connection, the first new attempt has no delay.** If the broker accepts the connection and drops it again each time, the service reconnects in a tight loop: 39 times in 10 seconds in the trial.

Three terms are used throughout:

- an **unreadable notification** is one that is not in the expected format, or that lacks one of its five values: the action's reference, the order, the kind of action, the outcome and the text;
- a **kept notification** is an unreadable one that was set aside, unchanged, for a person to look at;
- the service is **receiving** when the broker has confirmed its subscription and the subscription still exists. Being connected is not enough.

## Clarifications

### Session 2026-12-24

- Q: How long are unreadable notifications kept? → A: Without a limit. Each one stays until a person returns or removes it, like the failed messages of the other services.
- Q: Does a kept notification make the service unhealthy? → A: No. The service stays healthy, and the error in the log is the only sign. Unhealthy means that the service is not receiving.
- Q: Which side of ORD-0011 is corrected? → A: The order. It keeps two units of SKU-ELEC-005, now "Noise Cancelling Earbuds" at 179.99, and its total becomes 359.98.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - An unreadable notification is kept (Priority: P1)

A new version of the system changes the notification, and the notification service cannot read it. The operator sees an error that identifies the notification, finds it unchanged, and returns it to the service once the service has been corrected.

**Why this priority**: Today the notification is lost for good, and in the most likely case nothing says so.

**Independent Test**: Send the service notifications that are not in the format or lack a value, with a readable one after each. Look at the log and at what was kept.

**Acceptance Scenarios**:

1. **Given** a notification that is not in the expected format, **When** the service receives it, **Then** it is kept unchanged, one error is logged, and no simulated email is written.
2. **Given** a notification that lacks one of its five values, **When** the service receives it, **Then** the same happens, and the error names the missing value.
3. **Given** an unreadable notification and then a readable one, **When** the service receives them, **Then** the readable one is logged as usual.
4. **Given** a kept notification whose action reference can still be read, **When** the operator reads the error, **Then** it names the reference. Otherwise it names the message's own ID, if there is one.
5. **Given** a kept notification and a corrected service, **When** the operator returns it, **Then** it is logged like any other.
6. **Given** a kept notification that is returned but still cannot be read, **When** the service receives it, **Then** it is kept again. It does not go round in a loop.
7. **Given** a notification with a further value that the service does not know, **When** the service receives it, **Then** it is read as usual.

---

### User Story 2 - The service recovers, and never stops without a sign (Priority: P1)

The operator deletes the service's queue by mistake, or the broker refuses the service for a while. The service says so in its log and in its health, keeps trying, and receives again as soon as the broker lets it.

**Why this priority**: Today the service either looks healthy and receives nothing, or its process ends. Every later notification is lost or has to wait until somebody notices.

**Independent Test**: With a real broker, delete the queue, withhold a right and grant it later, and restart the broker. After each, watch health and log, and send a notification.

**Acceptance Scenarios**:

1. **Given** a service that is receiving, **When** its queue is deleted, **Then** it logs that it lost its subscription, reports unhealthy, sets up the queue again and receives the next notification, without a restart.
2. **Given** the broker refuses a step while the service starts, **When** this happens, **Then** the process keeps running, logs which step was refused, reports unhealthy and tries again with growing delays.
3. **Given** a missing right is granted later, **When** the next attempt runs, **Then** the service receives, without a restart.
4. **Given** a service that is receiving, **When** the connection or its channel fails, **Then** the process keeps running and recovers in the same way.
5. **Given** the connection breaks while a notification is being confirmed, **When** the service recovers, **Then** the notification is delivered again. It is not kept or reported as unreadable.
6. **Given** the service is connected but its subscription is not confirmed yet, **When** its health is read, **Then** it is unhealthy.
7. **Given** 20 failed attempts in a row, **When** the broker's connections are counted, **Then** the service has at most one.
8. **Given** a broker that accepts each connection and drops it at once, **When** the service tries again and again, **Then** the delays grow as for any other failure.

---

### User Story 3 - The service's behaviour is tested on every pull request (Priority: P2)

A maintainer changes the service or updates one of its packages. CI runs its tests and shows whether it still reads, keeps and recovers as described.

**Why this priority**: The service already stayed dead after a disconnect once, and only a review found it. The tests keep Stories 1 and 2 true.

**Independent Test**: Run the tests without a broker. Undo each fix of Stories 1 and 2 in turn, and see a test fail.

**Acceptance Scenarios**:

1. **Given** a pull request, **When** CI runs, **Then** the tests of the notification service run, and a failing one fails the check.
2. **Given** no broker, container or credential, **When** the tests run, **Then** they pass.
3. **Given** the orchestrator's notification message changes its shape, **When** CI runs, **Then** a test fails, before the two can disagree in operation.
4. **Given** the growing delays, **When** they are tested, **Then** no test waits for them in real time.

---

### User Story 4 - The seed orders agree with the products (Priority: P3)

An operator asks why ORD-0011 never arrived. The investigation no longer shows a contradiction that nobody intended.

**Why this priority**: Only the sample data is wrong. It can mislead the agent, which reported it in feature 037.

**Independent Test**: Compare each line of each seed order with the product and inventory records.

**Acceptance Scenarios**:

1. **Given** the seed data, **When** ORD-0011 is read, **Then** its line has the name and the price that the product record gives for its SKU, and its total equals the sum of its lines.
2. **Given** a seed order line that differs from its product, or a total that differs from its lines, **When** CI runs, **Then** a test fails and names the order.

---

### Edge Cases

- **Notifications sent while the queue does not exist are lost.** The broker has nowhere to put them. The service can only make this time short.
- **The unreadable notification cannot be set aside**, for example because a right is missing. It must not be thrown away. It stays in the queue, and the service treats this as a failure of the broker.
- **A notification is delivered twice**, for example after a broken connection. The simulated email may then be logged twice, as today.
- **An empty value.** An empty reference, order, kind, outcome or text counts as missing.
- **An outcome that the service does not know.** It is read as usual, because the service only passes it on. A new outcome must not stop notifications.
- **Many unreadable notifications in a row**, for example after a wrong release. Each one is kept and logged. Readable ones between them are still handled.
- **An installation from before this change.** The existing queue can hold waiting notifications. They must survive the upgrade, and the queue must still be accepted.
- **Going back to the old version.** The old service must still start with the changed broker setup.
- **The broker is down when the service starts.** As today: unhealthy, a log line for each attempt, growing delays.
- **The broker accepts the connection and then does not answer.** An attempt must end after a limited time and count as failed.
- **The broker freezes while the service is receiving.** Nothing tells the service. It must notice within 35 seconds, and then report unhealthy.
- **The broker accepts no messages for a while, because it is short of memory or disk.** Notifications wait, and nothing is lost. The service can still report healthy during this time. This is a known limit.
- **The connection setting is missing.** As today: the process ends at once and names the setting.

## Requirements *(mandatory)*

### Functional Requirements

**Unreadable notifications**

- **FR-001**: The service MUST treat a notification as unreadable if it is not in the expected format, or if one of its five values is missing, empty or not a text. Values that it does not know MUST NOT make a notification unreadable.
- **FR-002**: An unreadable notification MUST be kept, with its content unchanged, in a place of its own that survives a restart of the broker. No simulated email is written for it.
- **FR-003**: An unreadable notification MUST NOT be confirmed as done or removed from the queue before it has been set aside. If setting it aside fails, it stays in the queue.
- **FR-004**: For each kept notification the service MUST log one error with the reason, and the message's own ID, the action's reference and the order. An identifier that is missing, or does not look like one, is logged as not readable.
- **FR-005**: The log MUST NOT contain the content of an unreadable notification, apart from the values named in FR-004.
- **FR-006**: An unreadable notification MUST NOT stop or delay later ones, and MUST NOT be delivered again and again. The only exception is one that cannot be set aside (FR-003): the service then reports unhealthy and tries again with the delays of FR-013.
- **FR-007**: A person MUST be able to look at a kept notification and return it to the service without changing code. README.md MUST say how.
- **FR-008**: A kept notification MUST stay until a person returns or removes it. The system MUST NOT delete one by itself, whatever their number or age.
- **FR-009**: A kept notification MUST NOT make the service unhealthy. The error in the log (FR-004) is the only sign.
- **FR-010**: Only the notification service and the operator may read, change or remove kept notifications. No other service may gain a right through this feature.

**Recovery**

- **FR-011**: The process MUST NOT end because of anything the broker does: a refusal, a cancelled subscription, or a lost connection or channel, at any moment.
- **FR-012**: After any of these, the service MUST try again without a limit on the number of attempts, and MUST set up everything it needs again, including its queue.
- **FR-013**: The delays between attempts MUST grow as today, from 1 second to at most 30 seconds. They start again from the beginning only after the service has been receiving for at least 30 seconds.
- **FR-014**: An attempt that has not led to receiving within 30 seconds MUST be ended and count as failed.
- **FR-015**: The service MUST have at most one connection to the broker. A failed attempt MUST close its connection.
- **FR-016**: The health check MUST report healthy only while the service is receiving. A broker that freezes without closing the connection MUST be noticed within 35 seconds.
- **FR-017**: The service MUST log each loss of its subscription, channel or connection, each failed attempt with the step that failed and the next delay, and each time it starts receiving.
- **FR-018**: A failure to confirm a notification MUST be handled as a lost connection. It MUST NOT be reported as an unreadable notification.
- **FR-019**: No log line MUST contain the connection setting or a password.

**Tests**

- **FR-020**: The notification service MUST have automated tests for FR-001 to FR-006 and FR-011 to FR-019. They MUST run without a broker, a container, credentials or network access.
- **FR-021**: CI MUST run them on every pull request, in the present job of the service.
- **FR-022**: A test MUST compare the notification as the orchestrator really sends it with what the service reads, so that a change on one side alone fails CI.
- **FR-023**: No test MUST wait in real time for the delays of FR-013 and FR-014.

**Seed data**

- **FR-024**: ORD-0011 MUST agree with the product record of its SKU. The order is corrected, not the product: two units of "Noise Cancelling Earbuds" at 179.99, and a total of 359.98.
- **FR-025**: A test MUST compare the name and price of every seed order line with the product record, its name with the inventory record, and every total with the sum of its lines.

**Compatibility, verification and documentation**

- **FR-026**: The notification that the orchestrator sends MUST NOT change. An existing installation MUST be able to upgrade without deleting its data and without losing waiting notifications. The old version of the service MUST still work after the upgrade of the broker's setup.
- **FR-027**: Stories 1 and 2 MUST be verified with a real broker, before and after the change. The record MUST show what the old version did.
- **FR-028**: README.md and CLAUDE.md MUST describe kept notifications, how to return one, what the health check means, and how to run the tests.

### Key Entities

- **Notification**: the news that an action has ended: the action's reference, the order, the kind of action, the outcome and a text.
- **Kept notification**: an unreadable notification, unchanged, in a place of its own, until a person returns or removes it.
- **Subscription**: the broker's agreement to deliver notifications to the service. The broker can end it while the connection stays up.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In a run with a real broker, 100% of the unreadable notifications are kept and have an error in the log, and 100% of the readable ones between them are logged.
- **SC-002**: An operator can find a kept notification, and return it to a corrected service, with README.md as the only help.
- **SC-003**: After its queue was deleted, the service reports unhealthy within 5 seconds or is already receiving again, and it receives again within 10 seconds, if the broker lets it.
- **SC-004**: After a refusal of any length ends, the service receives within 60 seconds, without a restart.
- **SC-005**: In the whole verification run after the change, the process never ends by itself, and the broker never shows more than one connection of the service.
- **SC-006**: Undoing any one fix of Stories 1 and 2 makes at least one test fail.
- **SC-007**: The tests of the notification service take less than 30 seconds and need no credentials.
- **SC-008**: All seed order lines and totals agree with their products.
- **SC-009**: An installation with data from before the change starts after the upgrade, and the notifications that waited are logged.

## Assumptions

- **Kept notifications can hold a reason that a person wrote**, without a time limit, as the log and the actions' records already do (QUA-12).
- **The email stays simulated.** Sending real ones is a different feature.
- **Notifications can arrive more than once.** Recognising repeats is out of scope.
- **No AI model is involved.** The verification needs no Azure tokens. The evaluation's question about ORD-0011 checks only which tool is used, so the baseline stays valid.
- **Constitution.** The change stays on the message bus (Principle IV), whose rule on handling failed messages it now meets for this queue. It adds no approval and no mutation (Principle III), keeps the log structured and the health check in place (Principle VI), and puts no domain concept into the shared messaging library (Principle V). The plan's Constitution Check confirms this.
- **Out of scope:**
  - tests for `frontend/`, which is a scaffold (ACC-2);
  - a page or an endpoint for kept notifications;
  - a metric or an alert for them;
  - notifications that the broker loses while the queue does not exist;
  - encryption of the connection to the broker (SEC-9).
- **The register.** ISSUES.md is not edited in this feature's pull request. After the merge, a plain-git branch marks REL-13, REL-14, QUA-5 and QUA-14 as fixed. QUA-5's part about `frontend/` stays with ACC-2.
