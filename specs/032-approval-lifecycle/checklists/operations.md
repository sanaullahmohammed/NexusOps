# Operations and Upgrade Readiness Checklist: Approval Lifecycle

**Purpose**: Tests whether the written requirements let an operator upgrade, run, watch and roll back this
feature without surprises. It tests the documents, not the code.
**Created**: 2026-12-23
**Feature**: [spec.md](../spec.md)
**For**: the maintainer, at the pull request. Standard depth.

A ticked item is answered by the documents, at the place named after the arrow. An open item is a gap.

## The first start after the upgrade

- [x] CHK001 Is it specified which waiting actions expire at the first start, and from which moment their window counts? [Completeness, Spec §FR-007] → Edge Cases; contracts/bus-and-upgrade.md, "Upgrade"
- [x] CHK002 Is the operator told, before the step that cannot be undone, how to keep old actions and how to see which ones are affected? [Coverage, Spec §FR-036] → contracts/bus-and-upgrade.md, step 2, with a query; README.md, upgrade section
- [x] CHK003 Is it defined what happens if a window raised for the upgrade is lowered again too early? [Edge Case] → contracts/bus-and-upgrade.md, after the steps
- [x] CHK004 Is the outcome specified for an action in each open stage at the upgrade: validating, waiting and executing? [Coverage, Spec §FR-032] → contracts/bus-and-upgrade.md, table of open actions
- [x] CHK005 Is the promised time for ending overdue actions limited for a very large backlog? [Consistency, Spec §FR-002, §SC-003] → Edge Cases; plan.md, Performance Goals
- [x] CHK006 Are criteria defined by which an operator can tell that the upgrade has succeeded, for example what to query and which signals to expect after the first minutes? [Gap] → README.md, upgrade section (added after this checklist)

## Rollout order and rollback

- [x] CHK007 Is the deployment order given with the consequence of getting it wrong? [Clarity, Spec §FR-032] → contracts/bus-and-upgrade.md, steps 1 to 4
- [x] CHK008 Is the behaviour of each mix of old and new versions specified, and the one to avoid named? [Coverage, Spec §FR-032] → contracts/bus-and-upgrade.md, "Mixed versions"
- [x] CHK009 Does the documentation say what a rollback does to actions that have expired, wait, execute or are recorded as unconfirmed? [Recovery, Spec §FR-032] → contracts/bus-and-upgrade.md, "Rollback"
- [x] CHK010 Is it specified whether the schema change and the bus rights must be taken back in a rollback? [Recovery] → contracts/bus-and-upgrade.md, "Rollback": both can stay

## Settings

- [x] CHK011 Does every setting have a default, a valid range and the reason for its lower limit? [Clarity, Spec §FR-011, §FR-028] → contracts/settings-and-signals.md; research.md D11
- [x] CHK012 Is it unambiguous which actions a changed window affects? [Clarity, Spec §FR-001] → README.md, settings table; data-model.md §3
- [x] CHK013 Is the behaviour for an invalid value specified, with what the error may show? [Completeness, Spec §FR-028] → contracts/settings-and-signals.md

## Signals and runbook

- [x] CHK014 Is every new log event and metric specified with its level or unit, its fields or tags, and when it occurs? [Completeness, Spec §FR-025, §FR-026] → contracts/settings-and-signals.md
- [x] CHK015 Is a gauge without a value distinguished from an empty queue? [Clarity, Spec §FR-025] → contracts/settings-and-signals.md; README.md
- [x] CHK016 Is it stated how often a log line, a count and a notification can repeat? [Clarity] → contracts/deadlines-and-outcomes.md, "Delivery"
- [x] CHK017 Does the runbook say what to check for the new reason, when to wait, and what never to do after a fix by hand? [Completeness, Spec §FR-036] → README.md; contracts/settings-and-signals.md
- [x] CHK018 Is the new meaning of a row in query 2 defined, with its possible causes? [Clarity, Spec §FR-036] → README.md; contracts/settings-and-signals.md
- [x] CHK019 Is it quantified when an operator should act on a growing queue or on repeated `sweep_failed` lines? [Ambiguity, Spec §SC-007] → README.md, "Expiry" (added after this checklist)

## Outages and recovery

- [x] CHK020 Are requirements defined for the database, the bus and the orchestrator each being away when a deadline passes? [Coverage, Spec §FR-002, §FR-027] → Edge Cases
- [x] CHK021 Is it specified how an execution that waited out an outage is told apart from a lost one? [Clarity, Spec §FR-008, §FR-012] → research.md D5 and D6
- [x] CHK022 Are the cases that the feature does not repair stated as such? [Assumption] → Out of scope; plan.md, "What this does not solve"; Edge Cases
- [x] CHK023 Are requirements defined for more than one orchestrator, for the actions and for the gauges? [Coverage, Spec §FR-027] → contracts/settings-and-signals.md
- [x] CHK024 Is it specified what a wrong clock, or two orchestrators whose clocks differ, does to deadlines? [Gap, Assumption] → Edge Cases; README.md, "Expiry" (added after this checklist)

## Confidentiality

- [x] CHK025 Is it specified where a requester's display name and the reason of a request may appear, and where not? [Completeness, Spec §FR-016, §FR-020, §FR-029] → contracts/approval-endpoints.md
- [x] CHK026 Are approvers told where a rejection reason ends up, so that they put nothing confidential in it? [Coverage, Spec §FR-036] → README.md; the endpoint's description
- [x] CHK027 Do the rules on names in notifications agree with a reason that a person writes freely? [Consistency, Spec §FR-029, §SC-008] → SC-008, corrected on 2026-12-23
- [x] CHK028 Is it defined how long names and reasons are kept? Ended actions are never deleted, and this feature adds a free text to them. [Gap] — *Reviewed 2026-12-23: not defined. Registered as ISSUES.md QUA-12, fixed in #189.*

## Notes

- The first pass answered 24 of 28 items. CHK006, CHK019 and CHK024 were gaps in the documents and were closed the
  same day.
- CHK028 stays open on purpose. It is older than this feature, and goes to ISSUES.md as QUA-12 on the register branch
  after the merge.
- **Closed 2026-12-23**, against `fea3b76`, in ISSUES.md's tenth pass: CHK028 is QUA-12.
