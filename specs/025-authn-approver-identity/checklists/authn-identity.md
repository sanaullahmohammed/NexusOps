# Authentication and Identity Requirements Quality Checklist: Caller Authentication, Approver Identity and Session Ownership

**Purpose**: Unit tests for the requirements. Does spec.md, read with its Clarifications and Assumptions, state completely, unambiguously and testably:
- who may call what (US1, FR-001 to FR-005);
- who requested and who decided each approval-gated action (US2, FR-006 to FR-010, FR-016);
- whose conversation a session is (US3, US4, FR-011 to FR-015)?

Where the answer lives only in plan.md, research.md or the contracts, the item says so: the spec is what a reviewer holds the implementation to.

**Created**: 2026-12-10, after implementation and the second `/speckit-analyze`

**Feature**: [spec.md](../spec.md)

**Depth / audience**: standard, for PR review (chosen by the user on 2026-12-10). The upgrade and operations focus was not chosen, so deploy order, key rotation and the evaluation runner appear only where they bear on the three focus areas.

## Requirement Completeness

- [x] CHK001 Does the spec say exhaustively which endpoints stay anonymous? FR-003 names only "the health endpoints", and FR-004 says only that "the protected endpoints" are never served anonymously. Neither says whether Development-only surfaces, such as the API description and the liveness probe, are protected or open. [Completeness, Spec §FR-001, §FR-003, §FR-004]
- [x] CHK002 Does the spec cover a credential that is valid in every other respect but carries no stable identifier for the caller? Key Entities makes a stable identifier part of a caller identity, but FR-002's list of invalid cases (missing, malformed, expired, not accepted) does not include it. [Gap, Spec §FR-002, Key Entities]
- [x] CHK003 Does the spec define what makes two credentials "the same caller"? FR-008 (self-approval), FR-011 (session ownership) and FR-015 (the per-identity limit) each depend on it. The rule that the identifier is compared within its issuer and the display name is ignored appears only in plan.md and research.md. [Gap, Spec §FR-008, §FR-011, §FR-015, Key Entities]
- [x] CHK004 Are conflicting authentication settings covered by FR-004? An example is a production issuer and a local signing key configured together. Without a stated rule, accepting both would be a silent widening of trust, which FR-004's "no setting MAY bypass authentication" doesn't clearly forbid. [Gap, Spec §FR-004]
- [x] CHK005 Does the spec say whether refused approval attempts, a self-approval or a missing right, leave any audit trace? FR-016 puts identities "in full" only on the durable record of decisions, and FR-009 says a refusal never counts as a decision, so an attempted self-approval may survive only as a log line. [Gap, Spec §FR-008, §FR-009, §FR-016] — *Reviewed 2026-12-23: only the `approval.refused` log line, which holds a token and no identity. Minor, no register entry.*
- [x] CHK006 Does the spec say whether ending a session is subject to the chat cost guardrails? FR-015 scopes the per-caller limit to "the chat endpoint", and FR-014 says nothing about limits. The decision to keep ending outside the guardrails exists only in research.md D14. [Gap, Spec §FR-014, §FR-015]
- [x] CHK007 Is the requester defined only for actions requested through chat? FR-006 ties the requester to "the chat turn that requested it". If chat is the sole way an action can be requested, does the spec say so, so that a later request path can't leave the requester undefined? [Completeness, Spec §FR-006]

## Requirement Clarity

- [x] CHK008 Is "not one this service is configured to accept" (FR-002) specific enough to enumerate in tests? It needs the dimensions that make a credential unacceptable: signature, issuer, audience and validity window. SC-001's "every case" depends on that list. [Clarity, Spec §FR-002, §SC-001]
- [x] CHK009 Does FR-002's "the same unauthenticated response" rule out *any* difference between invalid cases, including diagnostic headers or error text, and not only a difference in status? "MUST NOT echo the credential" alone would allow a response that explains why the credential failed. [Clarity, Spec §FR-002]
- [x] CHK010 Does FR-005 say whether the not-permitted response may reveal which right is missing, or what the resource is? "Distinct from unauthenticated" fixes only one difference. [Clarity, Spec §FR-005]
- [x] CHK011 Is "a distinct, documented outcome" (FR-008) clear about what it must be distinct *from*? The candidates are: the not-permitted refusal of FR-005, which can share a status class with it; the "already decided" outcome; and FR-010's outcome. Is it also clear where the outcome must be documented? [Ambiguity, Spec §FR-005, §FR-008, §FR-010, §FR-022]
- [x] CHK012 Is "in full" (FR-016) defined for the durable record? It should say which attributes of the requester and the decider are kept: the identifier, the issuer, the display name. Key Entities says only that an identity "may carry a display name". [Clarity, Spec §FR-016, Key Entities]
- [x] CHK013 Are the properties of FR-016's "one-way tokens" stated? Three need deciding: is a caller's token stable across requests, so that log lines can be correlated; is it impossible to reverse; is it distinct from the session token that features 018 and 021 already log? [Clarity, Spec §FR-016]
- [x] CHK014 Does FR-004's "for a local setup" say what makes a setup local? It could be the environment name or the presence of a local signing key. The rule decides when the startup message must include the command that supplies the setting. [Ambiguity, Spec §FR-004]
- [x] CHK015 Does FR-012's "as feature 021 treats legacy sessions" say plainly whether a pre-feature session is left untouched, deleted on encounter, or left to expire? Feature 021 does different things for legacy data and for unreadable data. [Clarity, Spec §FR-012]

## Requirement Consistency

- [x] CHK016 Do FR-001 and SC-001 list the same things an unauthenticated request must never reach? FR-001 includes the guardrail permit and the token-budget charge. SC-001 names only the model, the conversation store and the workflow, so an unauthenticated request that spends a rate-limit permit would still pass SC-001. [Consistency, Spec §FR-001, §SC-001, §US1-1]
- [x] CHK017 Are FR-014's "deleting its history at once" and SC-005's "fresh conversation on its very next use" consistent with the edge case in which a turn still in flight recreates the session after it is ended? [Consistency, Spec §FR-014, §SC-005, Edge Cases]
- [x] CHK018 Is the identifier-format rule consistent between chat and session ending? The edge case rejects a malformed identifier "on a request to end a session" as invalid input. FR-011 and FR-017 leave chat's handling of a malformed identifier to existing behaviour, which mints a new session. Is the difference intended and stated? [Consistency, Spec §FR-011, §FR-017, Edge Cases]
- [x] CHK019 Do FR-011's "not logged as an event of its own" and FR-016's audit intent agree, with the trade-off recorded as an accepted risk? The trade-off is that cross-caller use of a leaked identifier can't be detected. It is answered in Clarifications. Check that the requirement text carries the rationale, not only the Q&A. [Consistency, Spec §FR-011, §FR-016, Clarifications]
- [x] CHK020 Is FR-008's permission for a requester to reject their own request consistent with FR-007? A self-rejection should record the requester as the decider, and the spec should say nothing treats that record as a separation-of-duties breach. [Consistency, Spec §FR-007, §FR-008, Assumptions]

## Acceptance Criteria Quality

- [x] CHK021 Can FR-006's "nothing the model produces MAY change it" be objectively verified? It needs a defined set of attempts: prompt claims, and arguments the model supplies to tools. US2 scenario 2 covers prompt text, but not tool arguments the model invents. [Measurability, Spec §FR-006, §US2-2]
- [x] CHK022 Is FR-011's "neither written nor kept alive" measurable as stated? It needs an observable criterion for "kept alive", such as an unchanged inactivity deadline. SC-004's "continues unchanged" leaves that open. [Measurability, Spec §FR-011, §SC-004]
- [x] CHK023 Is SC-004 stated as an outcome rather than in terms of "every test"? As written, it holds trivially for a suite that never tests the case. [Measurability, Spec §SC-004]
- [x] CHK024 Does SC-003 cover the concurrent case of FR-009, a self-approval racing another approver's approval, or only the sequential one? [Acceptance Criteria, Spec §SC-003, §FR-009, §US2-6]

## Scenario and Edge Case Coverage

- [x] CHK025 Does FR-010 cover an action requested during a mixed-version deployment, with no recorded requester, as well as one "pending from before this feature"? In such a deployment an older AgentHost talks to a newer workflow, or the reverse. Are deploy-order requirements stated at all, or left to plan.md? [Coverage, Gap, Spec §FR-010, §FR-017]
- [x] CHK026 Are requirements defined for a caller whose approval rights are removed between the request and the decision, or between two attempts? Is it stated that rights are judged when the decision is made? [Edge Case, Gap, Spec §FR-005, Edge Cases] — *Reviewed 2026-12-23: not stated. The role is read from the token when the request arrives, so a removed role works until the token expires. Minor, no register entry.*
- [x] CHK027 Are requirements defined for the configured issuer changing, through rotation or migration to another provider? Every session owner and every recorded requester is tied to an identity within that issuer. Would existing sessions and pending actions become orphaned, or unapprovable? [Edge Case, Gap, Spec §FR-008, §FR-011, Assumptions] — *Reviewed 2026-12-23: not defined. Registered as ISSUES.md SEC-10, fixed in #190.*
- [x] CHK028 Does FR-013's "another turn on the same identifier is saving at the same moment" state the expected result when the two turns belong to *different* callers? Each should land in its own session, and neither should see the other's turn. [Coverage, Spec §FR-013, §US3-4]
- [x] CHK029 Does FR-014 require the unconfirmed-deletion response to say whether a retry is safe? It should also say whether that response is distinguishable from the three indistinguishable cases (unknown, expired, another caller's). [Completeness, Spec §FR-014, Edge Cases]
- [x] CHK030 Does FR-015 say whether a request refused for authentication or for a missing right consumes any of the caller's allowance? US1 scenario 1 says an unauthenticated chat consumes no permit, but the not-permitted case is not stated. [Coverage, Spec §FR-001, §FR-005, §FR-015]

## Dependencies and Assumptions

- [x] CHK031 Is the assumption "the message bus is a trusted internal boundary" linked to a follow-up item? FR-006 and FR-007 are only as strong as that boundary: anything that can publish an approval message can claim any decider. [Assumption, Dependency, Spec §FR-006, §FR-007, Assumptions] — *Reviewed 2026-12-23: closed by feature 028 (ISSUES.md SEC-6).*
- [x] CHK032 Is the assumption "one person, two identities is the identity provider's job" stated as an explicit limit of FR-008's separation-of-duties guarantee? It belongs where a reader of FR-008 will find it, not only among the edge cases. [Assumption, Spec §FR-008, Edge Cases]
- [x] CHK033 Is the dependency on the configured issuer's choice of identifier recorded in the requirements? Some issuers give the same person a different identifier per client application. The advice for those issuers is in research.md and the README, not in the spec. [Dependency, Gap, Key Entities, Assumptions]

## Notes

- Check items off as they are reviewed: `[x]`.
- An item can be closed by spec text, or by naming the plan, research or contract decision that answers it and accepting that the spec delegates it.
- Spec edits after merge go into a follow-up, not into this feature's historical spec (FR-022).
- **Reviewed 2026-12-23**, against `fea3b76`, for ISSUES.md's tenth pass. The 33 questions still open then are closed:
  - answered by the spec, a later document or the code: CHK001, CHK002, CHK003, CHK004, CHK006, CHK007, CHK008, CHK009, CHK010, CHK011, CHK012, CHK013, CHK014, CHK015, CHK017, CHK018, CHK019, CHK020, CHK021, CHK022, CHK024, CHK025, CHK028, CHK029, CHK030, CHK032, CHK033;
  - not settled by this finished spec, with no gap found that is worth registering, and closed without an edit: CHK016, CHK023;
  - noted beside the question: CHK005, CHK026, CHK027, CHK031.
