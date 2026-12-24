# Bus Trust Requirements Checklist: Trust Between Services and the Message Bus

**Purpose**: Unit tests for the spec's English. These items check whether 028's requirements on bus
authorization, failure visibility, rollout and credentials, and verification are complete, clear,
consistent and measurable. They do not check the implementation.
**Created**: 2026-12-10
**Feature**: [spec.md](../spec.md) (with [plan.md](../plan.md), [research.md](../research.md), [contracts/](../contracts/))
**Depth / audience**: Standard, for PR review.

## Bus Authorization: Completeness

- [x] CHK001 Does FR-004's "every message type the system publishes or sends" say how replies are treated? Replies are sent to a requester's reply address, not published, and have no single publisher. data-model.md exempts four response types, but the spec never does. [Clarity, Spec §FR-004, §FR-006]
- [x] CHK002 Does the spec say how a new message type gets its trust class, and who decides it? Or does the spec rely on the declaration alone (FR-015)? [Gap, Spec §Key Entities]
- [x] CHK003 Are the three trust classes defined as exhaustive and mutually exclusive? The *Internal* class's definition includes "replies", which have no publisher under FR-004. [Consistency, Spec §Key Entities]
- [x] CHK004 Does FR-005's list of route-arounds cover every path the context names? Publishing into another participant's reply address, redeclaring an existing route with different properties, and publishing through the bus's administrative interface are not listed. [Completeness, Spec §FR-005, §FR-006]
- [x] CHK005 Is the integration test harness's use of the agent host's identity reconciled with FR-001's "No two participants MAY share one"? The edge case says it "acts as the agent host". [Consistency, Spec §FR-001, Edge Cases]

## Bus Authorization: Clarity and Conflicts

- [x] CHK006 Is "its own routing and queues" (FR-008) defined for a route that several participants use? A type route is configured by both its publisher and its consumers. The contract's *Accepted limits* let a consumer delete a type route that the publisher also relies on, which FR-008 as written forbids. [Conflict, Spec §FR-008 vs contracts/bus-rights.md]
- [x] CHK007 Does FR-005's "directly to a consumer's queue … MUST be refused" exempt the queue's own owner? The contract accepts that a consumer can write into its own endpoint. [Conflict, Spec §FR-005 vs contracts/bus-rights.md]
- [x] CHK008 Is the notification service's need to declare, and so be able to delete, the notification route reconciled with "may read only notifications and publish nothing" and with FR-008? [Consistency, Spec §Edge Cases, §FR-008]
- [x] CHK009 Is "messages addressed to it" (FR-007) defined in terms the reader can apply? For example, the messages of the types it consumes, plus replies to its own requests. [Clarity, Spec §FR-007]
- [x] CHK010 Is the residual risk stated as a requirement with a named home? Anything holding the agent host's credential can state any identity, and the spec says this is "documented in SEC-6's closing note", which lies outside this feature's deliverables. [Traceability, Spec §Assumptions, Edge Cases]

## Failure Visibility

- [x] CHK011 Is FR-011's "a bounded time of a few seconds" quantified in the spec, or delegated explicitly to configuration with stated limits? SC-006 repeats "a few seconds". [Clarity, Spec §FR-011, §SC-006]
- [x] CHK012 Is FR-011's scope, "a reply … to a stored reply address", consistent with the plan? The plan bounds every saga reply, in-context responses included (research D8). Or should the spec say "every reply the workflow sends"? [Consistency, Spec §FR-011 vs plan]
- [x] CHK013 Does the spec say what a dropped-reply log entry may and may not contain? Requester and decider identities travel in these flows, and 025 kept identities out of logs. [Gap, Spec §FR-011]
- [x] CHK014 Is FR-012's "MUST NOT report it as success" defined for publishes that happen after a consume completes, such as outbox delivery? There, no caller is waiting to be told. [Ambiguity, Spec §FR-012]
- [x] CHK015 Does FR-012's "the refused service MUST also log it" cover the notification service, which is not .NET, as well as the .NET services? [Coverage, Spec §FR-012] — *Reviewed 2026-12-23: yes, "the refused service" includes it, but a refused right ends the process with a stack trace instead of a log entry and a retry. Registered as ISSUES.md REL-14, fixed in #187.*
- [x] CHK016 Is FR-013's "existing request timeout" pinned to the paths it covers, so it can be checked against values? Approve, reject and each tool have different timeouts today. [Clarity, Spec §FR-013]
- [x] CHK017 Are recovery requirements defined for when a missing right is granted while a service runs? For example, the service resumes without a restart, or a restart is required. [Gap, Recovery] — *Reviewed 2026-12-23: not defined. `notification-service` does not recover by itself (ISSUES.md REL-14; since #187 it does). The .NET services were not tested for this.*
- [x] CHK018 Given that the domain services stay ready on a refused endpoint (FR-014), does the spec say how an operator is expected to notice it? Is the log alone stated as sufficient? [Coverage, Spec §FR-014]

## Rollout and Credentials

- [x] CHK019 Is "generated or supplied by the environment" (FR-016) specific about where generated credentials are kept, and who may read them? [Clarity, Spec §FR-016]
- [x] CHK020 Does the spec state a requirement that bus credentials never appear in logs, test output or drill records? FR-016 covers tracked files only. [Gap, Spec §FR-016]
- [x] CHK021 Is the fate of the old shared administrator account specified? Locally it survives on an existing volume, and in production it is removed after rollout. Is that a requirement, or only a documentation item under FR-020? [Completeness, Spec §FR-002, §FR-020]
- [x] CHK022 Is "without downtime" (FR-020) defined so that a rollout document can be judged against it? For example, no refused or lost message during the switch. [Measurability, Spec §FR-020]
- [x] CHK023 Does "only that participant is affected" (rotation edge case) say whether a brief reconnect failure of that participant is acceptable? [Clarity, Spec §Edge Cases]
- [x] CHK024 Are requirements defined for the automated real-bus tests' own credentials? For example, generated per run, never persisted or shared with a developer's local setup. [Gap, Spec §FR-017, §FR-018]
- [x] CHK025 Is the assumption that every deployment environment can hand each participant its own secret documented and validated? No production manifests exist yet. [Assumption, Spec §Assumptions]
- [x] CHK026 Is "the existing data stays usable" (existing-volume edge case) defined? For example, pending actions, queued messages and the old administrator account. [Clarity, Spec §Edge Cases, §FR-016]

## Verification and the Live Drill

- [x] CHK027 Is SC-001's "with any credential but the permitted publisher's" scoped so that it can be measured? Every other participant for every protected type, or a stated sample? [Measurability, Spec §SC-001]
- [x] CHK028 Are forged workflow events and replies covered by a success criterion or a drill step? An example is a forged "execution completed", the context's threat 4. SC-001 lists commands, decisions and requests only. [Coverage, Gap, Spec §Context, §SC-001]
- [x] CHK029 Is SC-003's "no participant connects with administrative rights" defined by an observable property, such as the identity's tags or permissions, so it can be checked? [Measurability, Spec §SC-003]
- [x] CHK030 Does SC-004's "changed only to supply the new identities" say what test changes are allowed, so a reviewer can tell a permitted change from a weakened test? [Clarity, Spec §SC-004]
- [x] CHK031 Does FR-019 require each "before" result to be reproduced before the "after" run counts? Otherwise a forged publish that failed before for another reason would still pass. [Clarity, Spec §FR-019]
- [x] CHK032 Are FR-019's drill contents and SC-002/SC-005's "in the live drill" claims consistent, item for item, now that SC-002 names the real-bus tests for delete, purge and rebind? [Consistency, Spec §FR-019, §SC-002, §SC-005]
- [x] CHK033 Is FR-010's "an action pending from before the upgrade MUST remain approvable" given a measurable acceptance criterion, beyond the drill's step 9? [Acceptance Criteria, Spec §FR-010]

## Dependencies and Assumptions

- [x] CHK034 Is trust in the bus's administrators and operators stated as an explicit assumption? D1's choice of bus rights alone rests on it, and research.md names it as the trigger to reopen signing. [Assumption, Gap, Spec §Assumptions]
- [x] CHK035 Is the dependency on the bus product's per-user rights model stated at the spec level as an assumption, while the requirements stay mechanism-neutral? [Dependency, Spec §Context]

## Notes

- **Reviewed 2026-12-23**, against `fea3b76`, for ISSUES.md's tenth pass. The 26 questions still open then are closed:
  - answered by the spec, a later document or the code: CHK002, CHK004, CHK005, CHK008, CHK009, CHK010, CHK016, CHK018, CHK019, CHK021, CHK023, CHK024, CHK029, CHK031, CHK032;
  - not settled by this finished spec, with no gap found that is worth registering, and closed without an edit: CHK014, CHK022, CHK025, CHK026, CHK027, CHK030, CHK033, CHK034, CHK035;
  - noted beside the question: CHK015, CHK017.
