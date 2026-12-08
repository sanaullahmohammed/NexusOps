# Cost Guardrails Requirements Quality Checklist: Cost Guardrails for the Chat Endpoint

**Purpose**: Unit tests for the requirements: whether spec.md (with plan.md and contracts/) states the chat cost guardrails completely, unambiguously and testably. The focus is abuse and cost-bypass resistance, and degradation and recovery.
**Created**: 2026-12-08
**Feature**: [spec.md](../spec.md)
**Depth / audience**: standard, for PR review (skill defaults; no focus was specified)

## Requirement Completeness

- [x] CHK001 Are the requirements for charging a request the caller cancels mid-call specified as fully as those for a failed call? The edge case covers only usage "already reported by the provider", which a cancelled call has none of. [Gap, Spec §Edge Cases "Caller disconnects", §FR-006] — *Resolved 2026-12-08: the Edge Cases bullet now charges a cancelled call an input estimate (analyze U1).*
- [ ] CHK002 Does the spec cover every way a billed model call can end (success, provider error, timeout, caller cancellation, host shutdown), and say what is charged for each? [Completeness, Spec §FR-006, §Edge Cases]
- [ ] CHK003 Is it specified which requests count toward the concurrency ceiling: all chat requests, or only those that reach the model? [Completeness, Spec §FR-005, §SC-003]
- [ ] CHK004 Are the observability requirements complete for degradation states as well as refusals, for example the tally becoming unreachable and recovering? [Completeness, Spec §FR-011, §FR-012]
- [ ] CHK005 Are the documentation requirements specific about what README, CLAUDE.md and ISSUES.md must each contain, and about when ISSUES.md changes (in this branch, or after merge)? [Completeness, Spec §FR-018]
- [ ] CHK006 Is the default for every configurable setting stated, including the trusted-proxy list? [Completeness, Spec §FR-010, §Assumptions "Defaults"]

## Requirement Clarity

- [ ] CHK007 Is "caller" defined precisely enough for IPv6, where one client may control a whole /64 range? Or is that recorded as an accepted limitation? [Ambiguity, Spec §FR-004, §Key Entities "Caller"]
- [ ] CHK008 Is "refused promptly" in FR-005 consistent with the 1-second bound in SC-003, and is that bound stated once rather than twice? [Clarity, Spec §FR-005, §SC-003]
- [ ] CHK009 Is the "non-zero size-based estimate" defined with a ratio or rule a reviewer can check, or is it deliberately left to the plan? [Clarity, Spec §FR-006, §Edge Cases "Missing usage data"]
- [ ] CHK010 Is "the last shared total it read" defined for an instance that has never reached Redis? [Clarity, Spec §FR-014, §Edge Cases "Redis unavailable at startup"]
- [ ] CHK011 Is "a single tally shared by every AgentHost instance" stated at the level of observable behaviour (one budget, never double-counted), rather than as a storage shape that later design revisions would contradict? [Clarity, Spec §FR-006, §Key Entities "Daily usage tally"]
- [ ] CHK012 Is the prompt-length unit unambiguous: UTF-16 code units, Unicode scalar values, or grapheme clusters? [Ambiguity, Spec §Edge Cases "Prompt length measurement"]

## Requirement Consistency

- [ ] CHK013 Is the order of checks (per-caller, concurrency, budget, prompt validation) stated identically in the spec assumptions and the response contract? Is its consequence (malformed requests use up allowance) stated in the edge cases? [Consistency, Spec §Assumptions "Order of checks", §Edge Cases; contracts/chat-guardrail-responses.md]
- [x] CHK014 Do FR-005 ("concurrent chat requests") and SC-003 ("concurrent model invocations") describe the same quantity? [Conflict, Spec §FR-005, §SC-003] — *Resolved 2026-12-08: SC-003 now says "concurrent chat requests being processed" (analyze I6).*
- [ ] CHK015 Are the Retry-After rules (whole seconds, minimum 1, rounded up) stated consistently for all three 429 refusals? [Consistency, Spec §FR-003, §FR-005, §FR-007, §Edge Cases "Clock and reset"]
- [ ] CHK016 Is "429 for all throttling, 400 only for a malformed prompt" consistent with every acceptance scenario and FR? [Consistency, Spec §Assumptions, §US1–US3]
- [ ] CHK017 Are the per-instance and shared scopes consistent? Per-caller and concurrency limits are per instance, and only the daily budget is shared; is that the same in every FR, assumption and success criterion? [Consistency, Spec §Assumptions, §FR-014, §SC-002, §SC-003]

## Acceptance Criteria Quality

- [ ] CHK018 Can SC-004 ("zero further model invocations until the next UTC midnight") be measured, given the stated overshoot and multi-instance-outage allowances? Should it carry those exceptions explicitly? [Measurability, Spec §SC-004, §Edge Cases "Overshoot", "Redis unavailable"]
- [ ] CHK019 Is the overshoot bound quantified: at most the concurrency ceiling times the per-request cost, per instance? Or is it only described? [Measurability, Spec §Edge Cases "Overshoot"]
- [ ] CHK020 Is SC-005's exception ("unless a different limit has since been reached") specific enough to judge pass or fail? [Measurability, Spec §SC-005]
- [ ] CHK021 Can SC-007 ("requests within all limits see no change") be verified objectively? Is the set of unchanged properties (status, body shape, session semantics, error handling) enumerated? [Measurability, Spec §SC-007, §FR-015]

## Scenario Coverage

- [ ] CHK022 Are the requirements for a request that passes admission but pushes the total over the ceiling (US3 AS4) consistent with the overshoot edge case? [Coverage, Spec §US3 AS4, §Edge Cases "Overshoot"]
- [ ] CHK023 Is the recovery scenario specified for the case where the budget is already exhausted from the local count, so that no further request is charged? Must the backlog still reach the shared tally? [Coverage, Recovery, Spec §FR-014]
- [ ] CHK024 Are requirements defined for writes to the shared tally whose outcome is unknown (timed out on the client, possibly applied on the server)? Must usage be counted exactly once, or is over-counting accepted, and by how much? [Gap, Recovery, Spec §FR-014]
- [ ] CHK025 Are the requirements for a process restart during a Redis outage stated? Is the usage counted locally but never sent lost, and is that accepted? [Coverage, Exception Flow, Spec §FR-006 "survives restarts", §FR-014]
- [ ] CHK026 Is the behaviour of an instance whose clock disagrees with others about the UTC day addressed, or explicitly out of scope? [Coverage, Edge Case, Spec §Edge Cases "Clock and reset"]

## Non-Functional Requirements (security and resilience)

- [ ] CHK027 Is a threat model stated: which attacker capabilities the guardrails must hold against (many addresses, forged forwarded headers, disconnect-to-avoid-charge, huge history in an existing session)? Is each mapped to a requirement or an accepted risk? [Traceability, Gap, Spec §Context, §Assumptions]
- [ ] CHK028 Is the trust model for forwarded addresses complete? Does it say how many proxy hops are honoured, and what happens with a malformed or multi-valued forwarded header? [Completeness, Spec §FR-004, §Edge Cases "Forwarded address"]
- [ ] CHK029 Does the spec bound how long a guardrail may add to a request while Redis is slow or hung, not only while it is down? [Gap, Non-Functional, Spec §FR-014]
- [ ] CHK030 Does the "no 5xx when Redis is unavailable" requirement state its scope: the guardrails only, or the endpoint as a whole? The latter is inherited from the session design. [Clarity, Spec §FR-014, §Edge Cases "Redis unavailable"]
- [ ] CHK031 Is the log-privacy requirement complete? Does it also cover logs written by framework components on the guardrails' behalf, not only the guardrails' own entries? [Completeness, Spec §FR-011]
- [ ] CHK032 Is conversation history (an existing session's stored turns) considered when bounding the cost of one request? Is it out of scope with a stated reason? The prompt cap bounds only the new turn. [Gap, Spec §US1 "Why this priority", §FR-001]

## Dependencies & Assumptions

- [ ] CHK033 Is the assumption that the provider reports usage that includes tool-calling round trips stated as an assumption, together with its fallback if it fails? [Assumption, Spec §Assumptions "daily ceiling is measured in tokens"]
- [ ] CHK034 Is the claim that the defaults are "sized for a demo or single-team deployment" backed by a reference figure, such as typical tokens per chat turn? Without one, the default daily ceiling's meaning in chats per day is unclear. [Assumption, Spec §Assumptions "Defaults"]
- [ ] CHK035 Is the dependency on the provider's billing behaviour for failed and cancelled calls documented? It is what justifies charging estimates. [Dependency, Spec §Edge Cases "Agent failure"]

## Notes

- Items are questions about the requirements text, not about the implementation. The analyze report (2026-12-08) found the same gaps: CHK001 and CHK002 correspond to finding U1, CHK007 to A1, CHK014 to I6, and CHK024 and CHK023 to the live-verification revisions recorded in research.md D4.
- Check items off as each is resolved in spec.md, or explicitly accepted as out of scope.
