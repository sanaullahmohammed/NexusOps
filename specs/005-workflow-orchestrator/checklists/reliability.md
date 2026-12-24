# Reliability & Messaging Requirements Checklist: Order Root-Cause Investigation Workflow

**Purpose**: Validate the quality (completeness, clarity, consistency, measurability) of this feature's requirements around degradation, concurrency, failure handling, and the domain-agnostic/domain-specific boundary — the areas of highest risk for a multi-service saga feature, and the ones the original request singled out for rigor (constitution Principles I, II, IV, V, VI).
**Created**: 2026-09-01
**Feature**: [spec.md](../spec.md)

**Note**: This checklist tests whether the *requirements* are well-specified — not whether the implementation (not yet written) behaves correctly. Items reference `spec.md`, `plan.md`, and `research.md` sections directly.

## Requirement Completeness

- [x] CHK001 Are requirements defined for an order whose line items reference a SKU present in one of Inventory/Product but not the other? [Completeness, Gap]
- [x] CHK002 Is a bound (or explicit "no bound") stated for the number of line-item SKUs a single investigation must handle? [Completeness, Gap, Scale]
- [x] CHK003 Are requirements defined for what the operator sees if they request an investigation for the same order twice before the first completes, beyond "each is independent" — e.g., is receiving two separate answers to the same question ever confusing enough to warrant its own requirement? [Completeness, Spec Edge Cases]

## Requirement Clarity

- [x] CHK004 Is "typical local development conditions" in SC-006 given any measurable boundary (hardware, concurrent load), or left to reader interpretation? [Ambiguity, Spec §SC-006]
- [x] CHK005 Is "reference not found" (Edge Cases) explicitly identified as the same concept as the `NotFound` status (Key Entities/Source Finding), or could a reader treat them as two different states? [Clarity, Spec Edge Cases / Key Entities]
- [x] CHK006 Does FR-009's "retried or reconciled" commit to one resolution strategy, or does it leave two materially different behaviors open at the requirements level? [Ambiguity, Spec §FR-009]

## Requirement Consistency

- [x] CHK007 Are the three sources (order, inventory, product) named consistently across User Stories, Functional Requirements, and Key Entities, or does phrasing drift (e.g., "stock position" vs. "inventory data" vs. "Inventory finding")? [Consistency]
- [x] CHK008 Do FR-006 and the Edge Cases entry on "order doesn't exist vs. Order service unavailable" use identical terminology throughout the spec, with no section at risk of conflating `NotFound` with `Unavailable`? [Consistency, Spec §FR-006]

## Acceptance Criteria Quality

- [x] CHK009 Given SC-005's Assumptions-section admission that verification is manual only, does the "100% of the time" phrasing in SC-005 still read as an objectively measurable criterion, or does it imply automated tooling the spec doesn't actually commit to? [Measurability, Spec §SC-005]
- [x] CHK010 Is SC-006's "not noticeably slower than asking... individually would be combined" measurable on its own, independent of the 3-second figure that precedes it? [Measurability, Spec §SC-006]

## Scenario Coverage

- [x] CHK011 Are failure requirements defined per-source (order vs. inventory vs. product independently), not just for the aggregate "one/two/all sources fail" cases? [Coverage, Spec §FR-004/FR-005]
- [x] CHK012 Are requirements defined for what the operator should do after receiving a `Degraded` or `Failed` result (e.g., retry guidance, expected wait before re-asking), or is that left unspecified? [Gap, Recovery Flow]
- [x] CHK013 Is it specified whether an operator may investigate any order, or whether an authorization/visibility boundary applies — or is that explicitly deferred? [Gap, Security] — *Reviewed 2026-12-23: there is no boundary per order: since feature 025, a caller with the chat role may investigate any order. Boundaries between tenants are ISSUES.md E-5.*

## Edge Case Coverage

- [x] CHK014 Is behavior specified for the case where the investigation's own durable record cannot be written (e.g., the persistence store is unavailable at investigation start, before any source has been contacted)? [Gap, Edge Case]
- [x] CHK015 Is behavior specified for a malformed (not merely nonexistent) order identifier, distinct from the "order not found" case? [Gap, Edge Case]

## Non-Functional Requirements

- [x] CHK016 Are observability/logging requirements specified for this feature's lifecycle (investigation started/degraded/completed), comparable in rigor to feature 002's FR-012 structured log events — or does this feature's spec stay silent on what, if anything, gets logged? [Gap, Non-Functional] — *Reviewed 2026-12-23: the spec is silent, and the workflow logs no progress. Registered as ISSUES.md REL-15, fixed in #189.*
- [x] CHK017 Are authorization requirements for who may request a root-cause investigation addressed, or explicitly marked out of scope rather than simply absent? [Gap, Non-Functional]

## Dependencies & Assumptions

- [x] CHK018 Is the assumption "a line item on an order references a product by SKU" traceable to a concrete data shape, or only asserted narratively? [Assumption, Spec Assumptions]
- [x] CHK019 Is the non-negotiable status of the locked technical decisions (MassTransit v8, RabbitMQ, PostgreSQL/EF Core) stated clearly enough that a future editor of this spec won't mistake them for an open implementation choice still up for debate? [Traceability, Spec Assumptions]

## Ambiguities & Conflicts

- [x] CHK020 Is the read/mutation distinction in FR-012 ("no approval gate... consistent with all other... read operations") stated precisely enough to preclude a future reader from assuming it also exempts a later mutating capability from Constitution Principle III? [Conflict-check, Spec §FR-012]
- [x] CHK021 Does FR-015's domain-pluggability requirement give a concrete, checkable test (not just a description) for what "removing this domain would not require changes to the core" means in practice? [Measurability, Spec §FR-015]

## Notes

- Check items off as completed: `[x]`
- This checklist intentionally does not duplicate `checklists/requirements.md` (the generic spec-quality gate produced during `/speckit-specify`, already 16/16 passing) — every item here targets reliability/messaging/domain-boundary requirement quality specifically, the areas the original feature request called out for rigor.
- Focus areas were inferred from feature content (heavy emphasis on degradation, concurrency, and the domain-agnostic/domain-specific boundary in `spec.md` and `research.md`) since no checklist-specific user input was supplied; depth is Standard, audience is a PR reviewer validating readiness before `/speckit-implement`.
- **Reviewed 2026-12-23**, against `fea3b76`, for ISSUES.md's tenth pass. The 13 questions still open then are closed:
  - answered by the spec, a later document or the code: CHK003, CHK005, CHK009, CHK015, CHK017, CHK020;
  - not settled by this finished spec, with no gap found that is worth registering, and closed without an edit: CHK002, CHK004, CHK010, CHK012, CHK014;
  - noted beside the question: CHK013, CHK016.
