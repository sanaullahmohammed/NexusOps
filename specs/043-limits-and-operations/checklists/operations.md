# Operations Checklist: Limits and Operations

**Purpose**: Are the requirements for upgrading, setting up and running this feature complete and clear? For the maintainer, at the pull request.
**Created**: 2026-12-24. Answered the same day by the author, against the finished feature.
**Feature**: [spec.md](../spec.md)

## Upgrade and going back

- [x] CHK001 Are the things that the new version refuses, and the old one allowed, named before the steps? [Completeness, contracts/approval-and-upgrade.md, README "Upgrading to this version"]
- [x] CHK002 Is the order of the rollout given, with what happens in the wrong order? [Completeness, research D9, README] The wrong order was not tried live.
- [x] CHK003 Is it stated what happens to the day's count, the conversations and the pending actions? [Coverage, Spec §FR-024]
- [x] CHK004 Is going back defined, with what the old version ignores? [Coverage, contracts/approval-and-upgrade.md]

## Settings

- [x] CHK005 Does every new setting have a default, a range and a meaning, the same in the contract and README? [Consistency, contracts/settings-and-signals.md]
- [x] CHK006 Are all six relations given with both keys, and is it said which must be longer? [Completeness, Spec §FR-017]
- [x] CHK007 Is it stated that the check cannot see different values in two services in production? [Coverage, Spec Edge Cases, README "Timeouts"]
- [x] CHK008 Is the difference between the checked relation (3 × the step) and the advised value (15 × the step + 1) explained? [Clarity, research D8, README]

## Signals

- [x] CHK009 Is each of the six kinds of failure defined, with what an operator does about it? [Completeness, Spec §FR-009, README "When the AI model fails"]
- [x] CHK010 Is it stated why `degraded` still answers `200`, and how long it lasts? [Clarity, Spec §FR-012, §FR-013]
- [x] CHK011 Is it stated what the health cannot know? [Assumption, Spec Assumptions, README]
- [x] CHK012 Is a threshold for an alert given as a number? [Measurability, README]
- [ ] CHK013 Is it stated what an operator does about `chat_guardrail.tally_degraded`? [Gap] Only in part. README says what it means, but not what to do: check Redis. Limits go on without it, so it was not added.
- [ ] CHK014 Is it clear whether the 1.5 and 3 seconds without Redis include a chat's own first work? [Ambiguity, Spec §FR-019] No. "Wait for it" was read as the store's part only: 1.3 and 2.6 s. The whole time was up to 1.58 and 2.91 s, so the first limit is missed by 0.08 s in the strict reading.

## The change of provider

- [x] CHK015 Are the steps before, during and after given, with how to see that each is done? [Completeness, Spec §FR-023]
- [x] CHK016 Is the case that the system cannot notice named, with what to do? [Coverage, Spec Story 5.5, README step 6]
- [x] CHK017 Is it stated what callers lose? [Coverage, README step 1]

## Redis and confidentiality

- [x] CHK018 Is the loss after a sudden end given as a number? [Measurability, Spec §FR-020]
- [x] CHK019 Is the warning about the append-only file next to the advice on persistence? [Completeness, research D3, README "Redis in production"]
- [x] CHK020 Is it defined exactly what logs, metrics and keys must not hold, and what may still name the provider's server? [Clarity, Spec §FR-007, §FR-011]

**Result:** 18 of 20. CHK013 and CHK014 are gaps in the wording. CHK014 is also reported in summary.md.
