# Requirements Quality Checklist: Azure AI startup validation & approval timeout

**Purpose**: Unit-test the *requirements* in spec.md/plan.md for completeness, clarity, consistency, and coverage (PR-reviewer audience, standard depth; scoping used spec-kit defaults — no scoping answers were needed)
**Created**: 2026-12-07
**Feature**: [spec.md](../spec.md)

## Requirement Completeness

- [x] CHK001 Are all three Azure AI settings and their "invalid" states (missing, blank, placeholder, malformed endpoint) enumerated? [Completeness, Spec §FR-001, §FR-003, §FR-004]
- [x] CHK002 Is the surface list for setup text exhaustive and named (CLAUDE.md ×3 sections, Evaluation banner, README §2)? [Completeness, Spec §FR-009]
- [x] CHK003 Are the pre-existing "fails its own ValidateOnStart()" claims addressed (verify, don't rewrite)? [Completeness, Spec §FR-013]
- [x] CHK004 Is the operator-visible side effect for the local AppHost topology stated? [Completeness, Spec Assumptions]
- [x] CHK005 Is a requirement defined for how the startup failure is surfaced to operators beyond the exception text (e.g. dashboard/log expectations under AppHost)? [Gap] — Deferred: under AppHost a crashed resource surfaces through Aspire's standard resource state and logs, as the spec's Assumptions say

## Requirement Clarity

- [x] CHK006 Is "placeholder" defined precisely enough to be tested (trimmed value wrapped in `<` `>`)? [Clarity, Spec Assumptions, Edge Cases]
- [x] CHK007 Is the timing of the API-key fallback relative to validation stated? [Clarity, Spec §FR-005]
- [x] CHK008 Is "wording parallel to /reject" backed by normative content rather than just a reference? [Clarity, Spec §FR-007; contracts/approval-timeout-responses.md]
- [x] CHK009 Is the treatment of whitespace-padded but otherwise valid values (e.g. `" https://x/ "`) specified? [Ambiguity, Spec Edge Cases] — resolved (round 1): padded Endpoint accepted only if `System.Uri` accepts it as given; padded DeploymentName/ApiKey unchanged

## Requirement Consistency

- [x] CHK010 Do FR-007, User Story 2 and the edge case agree that a retry returns AlreadyDecided with an outcome only once execution has finished, and never promised by the wording? [Consistency, Spec §FR-007, §US2, Edge Cases]
- [x] CHK011 Do spec, plan, research and contracts agree on the fallback alias and no new Endpoint/DeploymentName aliases? [Consistency, Spec §FR-005, research D3/D4]
- [x] CHK012 Is the 504 title change (approve now matches reject) reflected in both spec intent and contract? [Consistency, contracts/approval-timeout-responses.md]

## Acceptance Criteria Quality

- [x] CHK013 Is each success criterion objectively checkable without live credentials? [Measurability, Spec §SC-001..SC-005]
- [x] CHK014 Does every FR map to at least one task? [Traceability, tasks.md]
- [x] CHK015 Is SC-004 ("reaches a working agent service without consulting another source") objectively verifiable beyond reading each surface? [Measurability, Spec §SC-004] — Deferred: SC-004 is verified by reading each surface; an end-to-end first-time-developer run is out of scope

## Scenario & Edge Case Coverage

- [x] CHK016 Are both timeout causes (never delivered vs. delivered-but-slow) covered by one honest wording? [Coverage, Spec Edge Cases]
- [x] CHK017 Is the "valid config unchanged" regression scenario required? [Coverage, Spec §FR-012, §US1-7]
- [x] CHK018 Is secret non-disclosure in failure output specified? [Coverage, Spec §FR-002, Edge Cases]
- [x] CHK019 Are requirements stated for the Development-environment case where tracked placeholders are overridden by user secrets / env vars (precedence)? [Gap] — resolved (round 1) by standard configuration precedence, later wins: `appsettings.json` < `appsettings.{Environment}.json` < user secrets (Development only) < environment variables < command line; live runs C/D (env var overrode secrets) and the positive Development run are the evidence

## Dependencies, Assumptions & Boundaries

- [x] CHK020 Are out-of-scope items (ISSUES.md, saga code, constitution, Tension 4) explicit? [Boundary, Spec Assumptions]
- [x] CHK021 Is the dependency on test hermeticity (a developer's environment may already define the fallback variable) captured? [Assumption — tasks.md T003, research D5; add to spec Assumptions if desired]

## Notes

- Open items CHK005 and CHK015 are deferred (rationale inline); CHK009 and CHK019 were resolved in round 1.
- **Reviewed 2026-12-23**, against `fea3b76`, for ISSUES.md's tenth pass. The 2 questions still open then are closed:
  - deferred, for the reasons written beside them: CHK005, CHK015.
