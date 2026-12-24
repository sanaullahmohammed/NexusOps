# Operations Checklist: Investigation Lifecycle and Old Records

**Purpose**: Are the requirements for running, upgrading and cleaning up complete and clear? For the maintainer, at the pull request.
**Created**: 2026-12-24. Answered the same day by the author, against the finished feature.
**Feature**: [spec.md](../spec.md)

## What is removed, and when

- [x] CHK001 Is "personal data" defined as an exact list? [Clarity, Spec §FR-010, data-model §1]
- [x] CHK002 Is it defined from which moment the time counts, also after a correction and a note? [Clarity, Spec §FR-014]
- [x] CHK003 Is it stated what is never touched, whatever its age? [Coverage, Spec §FR-009, §FR-013]
- [x] CHK004 Can an operator tell removed data from data that was never known? [Clarity, Spec §FR-011, README "What is kept, and for how long"]
- [x] CHK005 Are the places named that can still hold names or reasons? [Coverage, Spec Assumptions, README]
- [x] CHK006 Is the price of the removal stated: nobody can show later who approved? [Assumption, Spec Assumptions]

## Upgrade and rollback

- [x] CHK007 Does the warning that data is removed for good come before the steps? [Completeness, Spec §FR-024, README "Upgrading to this version"]
- [x] CHK008 Can an operator see beforehand how many records are affected? [Coverage, README; tried live]
- [x] CHK009 Is the order of the steps given, with what happens in the wrong order? [Completeness, contracts/bus-and-upgrade.md] The wrong order was not tried live.
- [x] CHK010 Is the rollback defined, with what does not come back? [Completeness, Spec §FR-025]

## Reconciliation

- [x] CHK011 Is it defined which actions are open for reconciliation? [Clarity, data-model §1]
- [x] CHK012 Is it stated what the note does not do: name a person, or check the order? [Clarity, Spec Assumptions, README]
- [x] CHK013 Is it stated what happens if nobody ever notes it? [Coverage, README]

## Operation

- [x] CHK014 Are all six settings given with default, range and effect? [Completeness, contracts/settings-and-signals.md]
- [x] CHK015 Is "does not hold up requests" given as a number? [Measurability, Spec §SC-006]
- [x] CHK016 Is it stated that an end can be logged twice? [Clarity, README]
- [ ] CHK017 Is it defined after how many failed clean-ups somebody has to act? [Gap] No. README names the two log events and says that a failed clean-up is tried again. Old records only stay longer meanwhile, so no number was set.

**Result:** 16 of 17. CHK017 is a gap in the wording only.
