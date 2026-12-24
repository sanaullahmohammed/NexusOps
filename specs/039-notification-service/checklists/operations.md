# Operations Checklist: Notification Service

**Purpose**: Are the requirements for running, upgrading and repairing the service complete and clear? For the maintainer, at the pull request.
**Created**: 2026-12-24. Answered the same day by the author, against the finished feature.
**Feature**: [spec.md](../spec.md)

## Kept notifications

- [x] CHK001 Is it defined exactly when a notification counts as unreadable? [Clarity, Spec §FR-001]
- [x] CHK002 Is it specified what happens if a notification cannot be set aside? [Coverage, Spec §FR-003, §FR-006]
- [x] CHK003 Is it a stated decision that nothing limits or deletes kept notifications? [Completeness, Spec §FR-008]
- [x] CHK004 Is it stated how anyone learns of one, and that there is no alert? [Clarity, Spec §FR-009, Assumptions]
- [x] CHK005 Are looking, returning and removing described where an operator looks for them? [Completeness, Spec §FR-007, README "Kept notifications"]
- [x] CHK006 Is it defined who may read them, since they can hold what a person wrote? [Coverage, Spec §FR-010, Assumptions]

## Recovery and health

- [x] CHK007 Are all kinds of broker failure named, at start and while receiving? [Coverage, Spec §FR-011]
- [x] CHK008 Are the delays, their reset and the limit of an attempt given as numbers? [Measurability, Spec §FR-013, §FR-014]
- [x] CHK009 Is "healthy" defined so that it can be checked from outside? [Measurability, Spec §FR-016]
- [ ] CHK010 Is a time given for receiving again after a frozen broker answers? [Gap] Not in the spec. From FR-013 and FR-014 it follows that the next attempt comes within about 35 s. Seen: 26 s without Aspire's local proxy, up to 6 minutes behind it (summary.md).
- [x] CHK011 Is it stated what the log must say for each failure, and what it must never say? [Clarity, Spec §FR-005, §FR-017, §FR-019]

## Upgrade and rollback

- [x] CHK012 Is the order of the upgrade documented, and what happens in the wrong order? [Completeness, README "Upgrading to this version"]
- [x] CHK013 Are existing data and waiting notifications covered? [Coverage, Spec §FR-026, §SC-009]
- [x] CHK014 Is the rollback defined, with what is lost by it? [Completeness, README]
- [x] CHK015 Are the renamed log events listed for anyone who watches the old names? [Completeness, contracts/service-behaviour.md]

## Tests

- [x] CHK016 Is it stated what the tests do not prove? [Clarity, summary.md "Limits"]
- [x] CHK017 Is a change on only one side of the message covered by a requirement? [Coverage, Spec §FR-022]

**Result:** 16 of 17. CHK010 is a gap in the wording only. It needs no change in the service.
