# Operations and Evaluation Checklist: Agent Answers

**Purpose**: Tests whether the written requirements let a maintainer upgrade and roll back the agent, run the evaluation, and
know what its result proves. It tests the documents, not the code.
**Created**: 2026-12-24
**Feature**: [spec.md](../spec.md)
**For**: the maintainer, at the pull request. Standard depth.

A ticked item is answered by the documents, at the place named after the arrow. An open item is a gap.

## Upgrade to the Responses API, and rollback

- [x] CHK001 Are the settings that an existing installation must change for the upgrade specified, or is it stated that there are none? [Completeness] → README.md, Azure AI settings: the resource's address stays, `/openai/v1/` is added
- [x] CHK002 Is it specified which addresses are refused at start? [Clarity] → CLAUDE.md, Configuration
- [x] CHK003 Is it stated that the model must be available on the Responses API? [Dependency] → README.md, Azure AI settings
- [x] CHK004 Is the move to the Responses API, with the reasoning setting, covered by a requirement and a task? [Gap, Traceability] → Spec §FR-030, §FR-031; tasks.md T036a (added after this checklist)
- [x] CHK005 Are the plan's statements about packages and dependencies consistent with the change? [Conflict, Plan §Technical Context] → plan.md, Summary and Technical Context; tasks.md, standing rules; quickstart.md section 1 (added after this checklist)
- [x] CHK006 Does the rollback description say what happens with a model that refuses tools on the old API? [Recovery, Gap, Plan §Design notes] → plan.md, Design notes, "Rollback"; README.md, Azure AI settings (added after this checklist)
- [x] CHK007 Is it specified what a client must do when `pendingApprovals` is missing, for example during a rollback? [Recovery, Spec §FR-014] → plan.md, Design notes, "Rollback"

## Settings

- [x] CHK008 Are the valid values of the reasoning setting, its default and the handling of a wrong value specified? [Clarity] → CLAUDE.md, Configuration; README.md
- [x] CHK009 Is the default of the fixture setting given, with the warning not to use it outside an evaluation? [Completeness, Spec §FR-020] → research.md D5; CLAUDE.md, Configuration
- [x] CHK010 Is it defined that the rule about marked data survives an override of the instructions? [Coverage, Spec §FR-017] → research.md D2

## Running the evaluation and renewing the baseline

- [x] CHK011 Is every exit code defined, with "failed" and "not everything was measured" apart? [Clarity, Spec §FR-024] → contracts/evaluation.md; README.md, Evaluation
- [x] CHK012 Is it specified when a baseline must be renewed, and which runs cannot become one? [Completeness, Spec §FR-021, §FR-024] → README.md, "The baseline"; data-model.md section 5
- [x] CHK013 Are all conditions that decide the result recorded with the baseline? [Gap, Spec §FR-021] → README.md, "The baseline"; summary.md, Limits. The file itself still does not name the effort (added after this checklist)
- [x] CHK014 Is the handling of a daily budget that runs out during a run specified? [Edge Case, Spec §FR-024] → Edge Cases; contracts/evaluation.md, Requests
- [x] CHK015 Is it stated what a run leaves behind, and how that ends? [Coverage] → Edge Cases; quickstart.md section 3; README.md, Evaluation

## What a pass proves

- [x] CHK016 Is it stated that the answer rules are not proof, and that a person reads the printed answers? [Assumption, Spec §FR-011] → contracts/evaluation.md; README.md, Evaluation
- [x] CHK017 Is the claim that a weaker prompt or model loses points consistent with the measurements? [Conflict, Spec §User Story 4] → Spec §User Story 4; summary.md, Limits. QUA-2 counts as fixed in part (added after this checklist)
- [x] CHK018 Can SC-007 fail for a reason that matters? [Measurability, Spec §SC-007] → Spec §SC-007 and summary.md say that it is weak evidence, and why (added after this checklist)
- [x] CHK019 Is the comparison before and after specified with equal conditions? [Clarity, Spec §FR-028] → summary.md, "Which numbers to compare" (added after this checklist)

## Cost

- [x] CHK020 Is the limit for a full run a number that can be measured? [Measurability, Spec §FR-025, §SC-008] → 500,000 tokens; summary.md: 368,946
- [x] CHK021 Are the cost figures consistent between the documents? [Consistency] → quickstart.md section 3; tasks.md, Phase 8 (added after this checklist)

## Confidentiality

- [x] CHK022 Is it specified that a report never shows the token? [Completeness, Spec §FR-013] → FR-013; contracts/evaluation.md, Report
- [x] CHK023 Is it specified that a warning about an unreadable tool result leaves out its content? [Coverage] → tasks.md T016
- [x] CHK024 Is it documented for the maintainer which data the model provider keeps? [Gap] → Spec §FR-031; README.md, Azure AI settings (added after this checklist)
