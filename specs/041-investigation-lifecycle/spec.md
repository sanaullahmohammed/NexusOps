# Feature Specification: Investigation Lifecycle and Old Records

**Feature Branch**: `041-investigation-lifecycle`

**Created**: 2026-12-24

**Status**: Draft (clarified 2026-12-24)

**Input**: User description: "Investigation lifecycle and old records (ISSUES.md REL-15, QUA-12, QUA-15), the third of four features that finish the accepted register entries. An investigation that never gets its answers ends after a time limit; its start and end are logged with the completeness and the missing sources; ended investigations are deleted after 7 days. Ended refund and cancellation requests lose their names and reasons after 30 days, and the rest stays as a record, so a late decision still answers "already decided". Requests that need reconciliation by hand stay complete until somebody notes that they are reconciled. Both times are adjustable. The integration test of 100 approvals no longer fails only because the machine is slow."

## Context

The system keeps two kinds of records. An **investigation** collects what the order, inventory and product services know about one order. An **action** is a requested refund or cancellation, from the request to its end. ISSUES.md registers three gaps:

- **REL-15: an investigation can stay open forever, is never deleted, and leaves no trace in the log.** It waits until all three sources have reported. If one report is lost, nothing ends it. Nothing says that an investigation started, how it ended, or what was missing.
- **QUA-12: ended actions keep names and reasons forever.** Each record holds who asked and who decided, with name and identity, the reason for the request and the reason for a rejection. The reasons are free text and can name people.
- **QUA-15: one test can fail although nothing is wrong.** It sends 100 approvals around their deadlines and wants both sides to win at least once. No approval is sent more than half a second before its deadline, so on a slow machine all of them can expire. This happened once.

Reading the code for this spec added three points:

- **A caller never waits for a stuck investigation.** The agent gives up after 12 seconds and says so. Ending the record later is for the operator, not for the caller.
- **Nothing can say that a reconciliation is done.** An action whose outcome has to be checked by hand stays marked that way for good, and the runbook's list shows it forever. So no rule can tell when its record is no longer needed.
- **A missing requester already has a meaning.** Records from before feature 025 have no requester, and the system calls that "unknown". A removed name must not look the same.

Five terms are used throughout:

- an investigation is **stuck** if it is still open when its time limit has passed;
- an action has **ended** if it was executed, failed, rejected, or expired;
- the **personal data** of an action are the names and identities of the requester and the decider, and the reasons for the request and for a rejection;
- an action is **open for reconciliation** if its outcome has to be checked by hand and nobody has noted yet that this was done;
- the **retention time** is how long a record stays complete after its end.

## Clarifications

### Session 2026-12-24

- Q: What happens to the record of an ended action when its retention time has passed? → A: Its personal data is removed: the names, the technical identities and the reasons. The rest of the record stays.
- Q: How long do records stay complete after their end? → A: Actions 30 days, investigations 7 days. Both can be changed in the settings.
- Q: How does an operator note that an action was reconciled? → A: With a ready-made database command in README.md, beside the runbook's queries. It records the time, but not the person.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Every investigation ends, and the log says how (Priority: P1)

An operator looks into why an answer about an order was incomplete. The log shows when the investigation started, how it ended, and which source was missing. No investigation stays open.

**Why this priority**: Today a lost report leaves the record open for good, and nobody can see it without searching the database.

**Independent Test**: Run a complete investigation, one with a source stopped, and one whose report is lost. Compare the log and the records.

**Acceptance Scenarios**:

1. **Given** all sources answer, **When** an investigation runs, **Then** the log has one line for its start and one for its end, with the same reference, and the end says "complete".
2. **Given** the inventory service does not answer, **When** an investigation ends, **Then** its line in the log says "degraded" and names the inventory.
3. **Given** a report is lost, **When** the time limit has passed, **Then** the investigation ends, each source that never reported counts as missing, and the log says that the limit ended it.
4. **Given** the order itself was never reported, **When** the time limit ends the investigation, **Then** it ends as failed.
5. **Given** an investigation that the limit has ended, **When** a late report arrives, **Then** nothing changes and nothing fails.
6. **Given** the orchestrator was stopped while an investigation was open, **When** it starts again, **Then** the investigation gets the full limit from that start, so that waiting reports can still arrive.
7. **Given** a stuck investigation from before this change, **When** the new version has started, **Then** it ends in the same way.

---

### User Story 2 - Personal data does not stay forever (Priority: P1)

An action ended more than 30 days ago. Its record no longer says who asked, who decided, or why. It still says what happened to which order, when, and with what result.

**Why this priority**: Names and free text about people have no reason to stay for the life of the database.

**Independent Test**: End one action in each way, let the retention time pass, and compare each record before and after. Then decide one of them again.

**Acceptance Scenarios**:

1. **Given** an executed, failed, rejected or expired action, **When** its retention time has passed, **Then** its personal data is gone, and everything else in the record is unchanged.
2. **Given** such an action, **When** somebody approves or rejects it again, **Then** the answer is the same as before its data was removed.
3. **Given** an action that ended less than the retention time ago, **When** old records are cleaned up, **Then** nothing in it changes.
4. **Given** an action that waits for a decision or is being executed, **When** old records are cleaned up, **Then** nothing in it changes, whatever its age.
5. **Given** a record whose personal data was removed, **When** an operator reads it, **Then** it says that the data was removed and when. It does not look like a record whose requester was never known.
6. **Given** a different retention time was configured, **When** the system starts, **Then** that time applies to all ended actions.

---

### User Story 3 - A reconciled action can be closed (Priority: P2)

An operator has checked an action whose outcome was unclear, and has made the order and the stock agree. They note this. The action leaves the list of open ones, and its personal data goes when the retention time has passed since the note.

**Why this priority**: Without it, exactly these records would keep their personal data forever, and the runbook's list would only ever grow.

**Independent Test**: Create an action that needs reconciliation, let the retention time pass, note it as reconciled, and let the time pass again.

**Acceptance Scenarios**:

1. **Given** an action that is open for reconciliation, **When** its retention time passes, **Then** its record stays complete.
2. **Given** an operator who has reconciled it, **When** they note this as README.md describes, **Then** the runbook's list no longer shows it, and the record says when it was noted.
3. **Given** a noted action, **When** the retention time has passed since the note, **Then** its personal data is removed as in Story 2.
4. **Given** an action that needs no reconciliation, **When** somebody tries to note it as reconciled, **Then** nothing changes.
5. **Given** a noted action, **When** a late result still arrives and again needs checking, **Then** the action is open for reconciliation again and appears in the list.

---

### User Story 4 - Old investigations are deleted (Priority: P2)

An investigation ended more than 7 days ago. Its record, with the copy of the order, the stock and the products, is deleted.

**Why this priority**: The records serve nobody after the answer was given. They grow without limit and hold a customer's ID. But they hold no names.

**Independent Test**: Create investigations that ended before and after the limit of 7 days, and one that is open. Look at which remain.

**Acceptance Scenarios**:

1. **Given** an investigation that ended longer ago than its retention time, **When** old records are cleaned up, **Then** it is deleted, however it ended.
2. **Given** one that ended more recently, or is still open, **When** old records are cleaned up, **Then** it stays.
3. **Given** a deleted investigation, **When** a very late report for it arrives, **Then** it is ignored, and nothing fails.

---

### User Story 5 - The approval race test fails only for a reason (Priority: P3)

A maintainer sees the integration tests fail and can trust that something is wrong.

**Why this priority**: Only a test is affected. But it belongs to the only job that uses the real message bus, and a job that fails for no reason is soon ignored.

**Independent Test**: Run the test repeatedly, alone and beside other heavy work. Then break the rule that it checks.

**Acceptance Scenarios**:

1. **Given** a slow machine, **When** the test runs, **Then** some approvals still win and some still expire, and the test passes.
2. **Given** an action that ends in two ways, or an answer that contradicts the record, **When** the test runs, **Then** it fails as today.

---

### Edge Cases

- **A report and the time limit arrive together.** Exactly one of them ends the investigation. If they meet in the same moment, the one that lost may have written a line as well. The record is always right.
- **All reports are there, but the answer cannot be sent**, because the caller has left. The investigation ends as today.
- **Many old records at the first start**, for example 100,000 actions. They are cleaned up in portions. Requests, decisions and investigations go on meanwhile.
- **The database cannot be reached during a clean-up.** The failure is logged, nothing is half done within one record, and the next check tries again.
- **Two orchestrators clean up at the same time.** The result is the same as with one.
- **An action is corrected by a late result** (feature 032). The retention time counts from the correction.
- **A record without an end time**, from an old version. It must not stay complete forever: the last time that the record does hold counts.
- **An action that failed at validation**, so that nobody ever decided it. It has ended, and its personal data is removed as well.
- **A retention time is made shorter.** Records that are now too old are cleaned up at the next check. This cannot be undone.
- **Going back to the old version.** It must still start and answer. Removed data does not come back.

## Requirements *(mandatory)*

### Functional Requirements

**Investigations: end and log**

- **FR-001**: An investigation that is still open when its time limit has passed MUST be ended within 30 seconds after that. The limit is 60 seconds by default and adjustable. It MUST be longer than the longest normal investigation.
- **FR-002**: The limit MUST count from the start of the investigation or the last start of the orchestrator, whichever is later.
- **FR-003**: When the limit ends an investigation, each source that has not reported MUST count as timed out. The completeness then follows from the same rules as today: failed if the order is missing, otherwise degraded.
- **FR-004**: The start of an investigation MUST be logged with its reference and the order.
- **FR-005**: The end MUST be logged with the reference, the order, the completeness, the missing sources, the duration, and whether the limit ended it. A degraded, failed or stuck investigation MUST stand out from a complete one by its level.
- **FR-006**: These log lines MUST NOT contain the customer, or the content of the order, the stock or the products.
- **FR-007**: A report that arrives after the end or the deletion MUST change nothing and MUST NOT cause an error.
- **FR-008**: The answer that a caller gets MUST NOT change. A caller who has already left gets none.

**Investigations: deletion**

- **FR-009**: An ended investigation MUST be deleted when its retention time has passed: 7 days by default, adjustable. An open one MUST NOT be deleted.

**Actions: personal data**

- **FR-010**: When the retention time of an ended action has passed, its personal data MUST be removed: 30 days by default, adjustable. This means the names and technical identities of the requester and the decider, and both reasons. Everything else in the record MUST stay.
- **FR-011**: The record MUST say when its personal data was removed. This MUST be different from a requester who was never known.
- **FR-012**: A later decision on such an action MUST get the same answer as before the removal.
- **FR-013**: An action that has not ended, or that is open for reconciliation, MUST NOT be changed by the clean-up.
- **FR-014**: The retention time MUST count from the end of the action, from its correction by a late result, or from the note that it was reconciled, whichever is latest.

**Reconciliation**

- **FR-015**: An operator MUST be able to note that an action was reconciled. README.md MUST hold a ready-made database command for this, beside the runbook's queries. The operator only fills in the action's reference, and the command MUST show whether it noted anything.
- **FR-016**: The note MUST record its time. It MUST be possible only for an action that is open for reconciliation, and it MUST NOT change the outcome, the reason or any order.
- **FR-017**: The runbook's list MUST show only actions that are still open for reconciliation.
- **FR-018**: If a late result shows that the action has to be checked again, the note MUST no longer count.

**Clean-up in operation**

- **FR-019**: The clean-up MUST run by itself, at the start and then at least once an hour, in portions that do not hold up requests, decisions or investigations.
- **FR-020**: Each clean-up that changed something MUST log how many records it changed, by kind. A failed one MUST be logged and tried again. Neither line may contain personal data.
- **FR-021**: A failure of the clean-up MUST NOT stop the orchestrator or the checking of deadlines.
- **FR-022**: All times MUST be checked at startup. A value outside its range MUST stop the start and name the setting, like the present ones.

**The race test**

- **FR-023**: The test of 100 approvals MUST contain approvals that win and approvals that expire even if the system is several seconds slow. All its other checks MUST stay as strict as today.

**Compatibility, verification and documentation**

- **FR-024**: An existing installation MUST be able to upgrade without deleting its data. README.md MUST say, before the upgrade steps, that the first start removes the personal data of old actions, and how to prevent this.
- **FR-025**: The previous version MUST still start and answer on an upgraded database.
- **FR-026**: Stories 1 to 4 MUST be verified with the real system, before and after the change.
- **FR-027**: README.md and CLAUDE.md MUST name what is kept, for how long, how to change it, and how to note a reconciliation.

### Key Entities

- **Investigation**: one question about one order: its reference, the reports of three sources, its start, its end and its completeness.
- **Action**: one requested refund or cancellation: what, for which order, its course and result, and its personal data until that is removed.
- **Reconciliation note**: the statement that a person has checked an unclear outcome and set it right, with its time.
- **Retention time**: one for investigations and one for actions.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: With the default settings, no investigation is open for longer than 90 seconds while the system runs.
- **SC-002**: From the log alone, an operator can say of each of three investigations (complete, a source stopped, a report lost) how it ended and what was missing.
- **SC-003**: Within one hour after its retention time, 100% of the ended actions hold no personal data, except those that are open for reconciliation.
- **SC-004**: For every kind of ended action, a decision made after the removal gets word for word the same answer as one made before.
- **SC-005**: Within one hour after their retention time, 100% of the ended investigations are deleted.
- **SC-006**: While 100,000 old records are cleaned up, a refund can be requested and approved, and neither step takes more than one second longer than without the clean-up.
- **SC-007**: An operator can find an action that needs reconciliation and note it as done, with README.md as the only help.
- **SC-008**: The race test passes 10 of 10 times, 5 of them beside work that keeps all processors busy.
- **SC-009**: An installation with data from before the change starts, and its open actions can still be decided.

## Assumptions

- **Accepted price of removing the identities.** After the retention time, nobody can show who approved an action, only that it was approved.
- **No outside rule for the retention times.** The people and orders of this system are made up, so no law sets a time. Real use would need its own check.
- **Accepted limits of the reconciliation note.** It records when, but not who. It needs access to the database, which the runbook's queries need already. No service gets a new address, message or right for it.
- **Failed or degraded.** ISSUES.md proposes that the limit ends every stuck investigation as failed. This spec uses the present rules instead, so that a record with a known order says what is really missing.
- **The time limit of 60 seconds.** A normal investigation takes at most about 10 seconds, and the caller waits 12.
- **An investigation changes nothing.** So ending one early puts no order at risk, and no approval is involved.
- **Constitution.** The clean-up changes only the system's own records, no order and no stock, so it is no side effect that needs an approval (Principle III). It stays in the parts that may name domain concepts (Principle V), and adds logs (Principle VI).
- **Out of scope:**
  - personal data in the log, in simulated emails, in failed messages that were set aside, and in backups. README.md names these places;
  - removing the data of one person on request;
  - conversations, which already end after 30 minutes without use;
  - an archive or an export of old records;
  - a page or a list for past investigations;
  - retrying a lost report.
- **The register.** ISSUES.md is not edited in this feature's pull request. After the merge, a plain-git branch marks REL-15, QUA-12 and QUA-15 as fixed.
