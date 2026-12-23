# Session Store Requirements Quality Checklist: Session Store Hardening

**Purpose**: Unit tests for the requirements: whether spec.md (with plan.md, research.md and contracts/) states the session store's guarantees completely, unambiguously and testably. The focus is atomic saves under concurrency (US1, FR-001 to FR-003), and the time bound with degraded-store behaviour (US2, US4, FR-004 to FR-006, FR-009, FR-013).
**Created**: 2026-12-09
**Feature**: [spec.md](../spec.md)
**Depth / audience**: standard, for PR review (skill defaults, confirmed by the user on 2026-12-09)

## Requirement Completeness

- [x] CHK001 Does the spec define the outcome when a save and a removal of the same session overlap? An example is a turn saving to a record that another turn is removing as unreadable, under FR-008's "removing it when it is encountered". FR-001 makes a save atomic only with respect to other saves. [Gap, Spec §FR-001, §FR-008]
- [x] CHK002 Does FR-009 name the category for a store failure that is none of the four, such as a server-side error that is neither a type error nor a permission error? Without one, two implementations can label it differently. [Gap, Spec §FR-009]
- [x] CHK003 Does the spec state what the caller learns when a *successful* turn's save is unconfirmed? FR-013 covers only the failure path's 500. US2 scenario 2 says only that the answer is returned and an entry is logged. [Completeness, Spec §FR-013, §US2-2] — *Reviewed 2026-12-23: not stated, and the caller learns nothing: only `session.degraded` is logged. Minor, no register entry.*
- [x] CHK004 Is a time budget specified for every follow-up command after a read? The Expiry edge case gives the refresh the read's own bound. FR-008's removal of unreadable data states no budget, so a read could take longer than one bound. [Completeness, Spec §FR-004, §FR-008, §Edge Cases "Expiry"]
- [x] CHK005 Is the behaviour of an in-flight bounded save during host shutdown specified, or excluded as unchanged? [Gap, Edge Case, Spec §Edge Cases "The bound and cancellation"]

## Requirement Clarity

- [x] CHK006 Does FR-004 state unambiguously that no error response is returned when the bound expires? "Neither MUST produce an error response" read as "is not required to". [Ambiguity, Spec §FR-004] — *Resolved 2026-12-09: FR-004 now says "The service MUST NOT return an error response in either case" (analyze A1).*
- [x] CHK007 Does FR-006 list every invalid value that the contracts reject, including values above 60000? [Clarity, Spec §FR-006, §US4-1] — *Resolved 2026-12-09: FR-006 and US4 scenario 1 now include "above 60000" (analyze I1).*
- [x] CHK008 Is the order in "the order their saves complete" the order the store applies the saves? It must agree with a late save landing after a turn that started later, and with "most recent" in US1 scenario 3. [Clarity, Spec §Edge Cases "Ordering of concurrent turns", "A write that times out but lands later", §US1-3]
- [x] CHK009 Does "carries only the hashed session token" mean "no raw session identifier and no conversation text"? The entry also carries a category, two counts and a timestamp. [Ambiguity, Spec §US4-3, §FR-009]
- [x] CHK010 Is the number of daily-tally store calls per chat stated? SC-002's and US2 scenario 4's "on top" allowance can only be computed from it. Is feature 018's 250 ms bound recorded as a dependency that this allowance must track? [Clarity, Dependency, Spec §SC-002, §US2-4]

## Requirement Consistency

- [x] CHK011 Is the configurable range consistent with the store client's own command timeout? Research D5 keeps StackExchange.Redis's `AsyncTimeout` at 5000 ms, and E4(b) measured the client failing a stalled command at 5009 ms. During a stall, a bound above about 5 s therefore never fires, because the client times the command out first. FR-006, the contract and the docs allow up to 60000 without saying so. [Conflict, Spec §FR-006, §US4; research D5, D7, E4] — *Resolved 2026-12-09: documented rather than changed, by the user's decision (spec Clarifications). FR-006 now requires the documentation to state the ceiling. The contract, research D5, README and CLAUDE.md say so.*
- [x] CHK012 Is the expiry rule consistent with a best-effort refresh? The edge case said any successful read restarts the window, but the refresh can be skipped or can fail. [Consistency, Spec §Edge Cases "Expiry", §FR-003] — *Resolved 2026-12-09: the edge case now says each save restarts the window, and a fully readable read restarts it best-effort (analyze I8).*
- [x] CHK013 Is the disconnect rule consistent with FR-007's rule that a failed model call still saves the user turn? "Disconnects before the model answers has nothing saved" contradicted it when the model call fails for a reason other than the cancellation. [Consistency, Spec §Edge Cases "The bound and cancellation", §FR-007] — *Resolved 2026-12-09: the edge case now separates a disconnect that cancels the model call from a model failure after a disconnect (analyze A2).*
- [x] CHK014 Is "starts afresh once" consistent with a rolling deploy, where old and new instances serve side by side? [Consistency, Spec §Assumptions "Legacy sessions are treated as expired"] — *Resolved 2026-12-09: now "once per cutover", with the alternating case stated and the decision recorded in Clarifications (analyze I2).*
- [x] CHK015 Do FR-004's "logged as a degraded write" and FR-013's "report whether the store confirmed it" describe the same set of saves? Every logged degraded write should be reported unconfirmed. Any unconfirmed save that is not logged, such as one cancelled by its caller, should be named. [Consistency, Spec §FR-004, §FR-013, §FR-009]

## Acceptance Criteria Quality

- [x] CHK016 Do SC-001 and FR-011 require evidence that the saves actually overlapped, so a run whose saves never overlapped cannot pass vacuously? The first live race design missed on all three attempts and lost nothing. quickstart.md's `raced=yes` now guards this, but the spec does not ask for it. [Measurability, Gap, Spec §SC-001, §FR-011]
- [x] CHK017 Are "normal time" (SC-002, US2 scenario 4) and "latency unchanged" (US2 scenario 3) defined measurably? Model latency varies between calls and under concurrency, so a baseline taken from one call makes any threshold noisy. [Measurability, Ambiguity, Spec §SC-002, §US2-3, §US2-4]
- [x] CHK018 Is "healthy" in SC-003 and US2 scenario 3 quantified, for example as a round-trip range the default bound must cover? The headroom claim in the Assumptions has no figure. [Measurability, Spec §SC-003, §US2-3, §Assumptions "Default time bound"]
- [x] CHK019 Do the live checks have explicit pass criteria for a stall, for concurrency under a stall, and for nothing being cut off while the store is healthy? [Acceptance Criteria, Spec §FR-011, §SC-002, §SC-003, §US2-4] — *Resolved 2026-12-09 in quickstart.md §3b rather than in the spec (analyze C1 to C3):*
  - *baseline + 2 bounds + 250 ms;*
  - *busy `slowest=` at least 4 s below the before run;*
  - *no `session.degraded` outside the degraded phases.*

## Scenario Coverage

- [x] CHK020 Is the outcome specified when the read is cut off but the save succeeds? The turn runs without history and is then appended to the existing session. The stored conversation then contains a turn answered without its context. Is that stated as intended? [Coverage, Spec §US2-1, §FR-007] — *Reviewed 2026-12-23: not stated as intended. The turn runs without history and is then added to the session, and the response does not say so. Minor, no register entry.*

## Edge Case Coverage

- [x] CHK021 Is the first call after a restart addressed at the 1000 ms default? ISSUES.md QUA-8 recorded a 250 ms bound tripping once on a cold start. The spec cites it only to justify the looser default, without saying whether a cold-start trip at 1000 ms is ruled out or accepted. [Edge Case, Spec §Assumptions "Default time bound"]
- [x] CHK022 Is the cap behaviour specified when one save is larger than the cap? For example, a cap of 1, which `Session:MaxTurns` allows, keeps only the assistant message of a two-message turn. [Edge Case, Spec §Edge Cases "The turn cap", §FR-003]
- [x] CHK023 Does the spec say whether a save that lands late can resurrect a session that has expired in the meantime, holding only that late message? Each of the two edge cases implies this, but neither states it. [Edge Case, Spec §Edge Cases "A write that times out but lands later", "A session that expires mid-turn"]

## Non-Functional Requirements

- [x] CHK024 Is the cost of abandoned calls bounded in the requirements? Two figures matter: how long an abandoned call can stay pending (until the client's own timeout frees it), and how many can accumulate during a long stall at a given request rate. [Non-Functional, Gap, Spec §FR-004, §FR-005]

## Dependencies & Assumptions

- [x] CHK025 Is "the store client never resends a command" recorded as a dependency on the client library's behaviour? It should cite its evidence (research E4) and say what would break if a later client version retried. [Assumption, Dependency, Spec §Assumptions "No retries", §Edge Cases "A write that times out but lands later"]
- [x] CHK026 Is the edge case's "the documentation says so" tied to an operator-facing document? The headroom guidance was only in contracts/session-store-settings.md. [Traceability, Spec §Edge Cases "The bound versus slow-but-healthy stores", §FR-012] — *Resolved 2026-12-09: README.md's `### Conversation sessions` now has a "Tuning the bound" note with the contract's guidance.*

## Notes

- Items are questions about the requirements text, not about the implementation. The implementation was verified separately: 312/312 tests and the live drill (summary.md).
- Items CHK006, CHK007, CHK012, CHK013, CHK014 and CHK019 trace to the analyze findings resolved on 2026-12-09. They are A1, I1, I8, A2, I2 and C1 to C3 respectively.
- CHK011 was new, and the most consequential item. The bound's documented range went past what the client's own timeout lets it reach. The user chose to document the ceiling. The range and code are unchanged.
- CHK016 comes from the before-run's first race design, which passed vacuously.
- Check items off as each is resolved in spec.md, or explicitly accepted as out of scope.
- **Reviewed 2026-12-23**, against `fea3b76`, for ISSUES.md's tenth pass. The 18 questions still open then are closed:
  - answered by the spec, a later document or the code: CHK001, CHK002, CHK004, CHK008, CHK009, CHK015, CHK016, CHK017, CHK022, CHK025;
  - not settled by this finished spec, with no gap found that is worth registering, and closed without an edit: CHK005, CHK010, CHK018, CHK021, CHK023, CHK024;
  - noted beside the question: CHK003, CHK020.
