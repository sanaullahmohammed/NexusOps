# Implementation Plan: Investigation Lifecycle and Old Records

**Branch**: `041-investigation-lifecycle` | **Date**: 2026-12-24 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/041-investigation-lifecycle/spec.md`, clarified 2026-12-24.

## Summary

This closes ISSUES.md REL-15, QUA-12 and QUA-15 ([research.md](research.md)):

1. **Investigations end (D4, D7).** A periodic check reports overdue investigations to the saga, which ends them by its present rules. Start and end
   are logged.
2. **Old records (D1, D2, D6).** An hourly clean-up removes the personal data of ended actions after 30 days, and deletes ended investigations
   after 7 days.
3. **Reconciliation (D6).** A command in README.md notes that an action was reconciled. Until then its record stays complete.
4. **The race test (D8).** Some approvals now win or expire with a wide margin.

There is one migration with two columns, one internal message, and six optional settings. There is no new package, project, endpoint or
participant.

**Two decisions differ from the register.** The limit ends an investigation with a known order as degraded, not as failed. And the clean-up changes
the records directly instead of asking the saga, because no decision is needed (D1).

## Technical Context

**Language/Version**: C# 14 / .NET 10.

**Primary Dependencies**: MassTransit 8.5.13, Entity Framework Core 10.0.16 with Npgsql, unchanged.

**Storage**: PostgreSQL. Two new columns in `OrderActionSagaState`; `OrderInvestigationSagaState` keeps its form.

**Testing**: `NexusOps.Tests` (xUnit, no containers), `NexusOps.IntegrationTests`, and a live check with the real AppHost.

**Target Platform**: Local Aspire with Docker; CI on GitHub Actions.

**Project Type**: A distributed .NET service set with one Node.js service, orchestrated by Aspire.

**Performance Goals**: no investigation open for more than 90 s (SC-001). 100,000 old records are cleaned up while no request or approval gets more than
one second slower (SC-006). The trial needed 2.6 s and showed no slowdown.

**Constraints**:
- a clean-up never overwrites a late result (D1);
- the previous version works on the upgraded database (D3);
- no log line holds personal data or the content of a record.

**Scale/Scope**: about 14 new and 10 changed production files, 6 new and about 10 changed test files.

No NEEDS CLARIFICATION remains.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.* Checked against version 2.1.1.

- [x] **I. Cognition/Durability boundary.** All changes are in the orchestrator. The agent and its tools do not change.
- [x] **II. Curated tool boundaries.** Not touched.
- [x] **III. Approval-gated side effects.** No order, stock or notification is changed or sent. The clean-up changes only the system's own records.
- [x] **IV. Message-driven integration.** The new message stays inside the orchestrator and uses the bus. No domain service is called in a new way.
- [x] **V. Domain isolation.** Everything that names an order is in the two saga folders, the contracts and the bus declaration. The new base class
  in `Hosting/` names no domain concept.
- [x] **VI. Observability first.** Seven new log events. Health checks do not change.

**Tech Stack.** Unchanged. **Development Workflow.** The branch was created with `/speckit-git-feature`.

**Post-design re-check (after Phase 1):** all six gates still pass.

## Project Structure

### Documentation (this feature)

```text
specs/041-investigation-lifecycle/
├── spec.md, plan.md, research.md, data-model.md, quickstart.md
├── contracts/
│   ├── settings-and-signals.md  # settings, log events, the operator's command
│   └── bus-and-upgrade.md       # the new message, upgrade and rollback
├── checklists/requirements.md
└── tasks.md                     # /speckit-tasks
```

### Source code (repository root)

```text
NexusOps.WorkflowOrchestrator/
├── Hosting/PeriodicCheck.cs                     # NEW: the part that every periodic check shares (D5)
├── OrderInvestigation/
│   ├── OrderInvestigationLifecycleOptions.cs    # NEW: four settings
│   ├── OrderInvestigationLimit.cs               # NEW: the only place that computes the limit
│   ├── OrderInvestigationQueries.cs             # NEW: overdue, and due for deletion
│   ├── OrderInvestigationStore.cs               # NEW: interface and EF implementation for the check and the deletion
│   ├── OrderInvestigationSweep.cs               # NEW: publishes one message per overdue investigation
│   ├── OrderInvestigationCleanup.cs             # NEW: deletes in portions
│   ├── OrderInvestigationLog.cs                 # NEW: its log events
│   ├── OrderInvestigationSaga.cs                # the limit, the log, the injected clock
│   └── ServiceCollectionExtensions.cs           # registration
├── OrderAction/
│   ├── OrderActionRetentionStore.cs             # NEW: interface and EF implementation for the clean-up
│   ├── OrderActionCleanup.cs                    # NEW: removes personal data in portions
│   ├── OrderActionDeadlineSweep.cs              # moves onto the base class
│   ├── OrderActionQueries.cs                    # due for the clean-up
│   ├── OrderActionSaga.cs                       # a correction clears the note
│   ├── OrderActionSagaState.cs, OrderActionLifecycleOptions.cs, OrderActionSagaLog.cs, ServiceCollectionExtensions.cs
│   └── Migrations/                              # NEW: AddReconciledAtAndPersonalDataRemovedAt
└── Messaging/WorkflowOrchestratorBus.cs         # passes the configuration on
NexusOps.Contracts/Messages/OrderInvestigationOverdue.cs   # NEW
NexusOps.Contracts/Bus/BusDeclaration.cs                   # one row
NexusOps.Tests/WorkflowOrchestrator/, NexusOps.Tests/Bus/  # quickstart.md section 2
NexusOps.IntegrationTests/                                 # RecordLifecycleTests (new), ApprovalLifecycleTests, the fixture
README.md, CLAUDE.md
```

**Structure decision.** No new project. `AppHost.cs` does not change: it already loads the generated rights.

## Design notes

- **Never write the clean-up as `Take(n)` with `ExecuteUpdate`.** It removes data that must stay (D1). A comment at the code says so, and an
  integration test with a held row fails if somebody shortens it.
- **The offline tests run the due expressions over lists,** as they do for `OrderActionQueries`. Only the integration suite has a real database.
- **The integration test reads the reconciliation command from README.md,** so the text that the operator copies is the text that was tested.
- **`dotnet ef` is not installed here** and raises `ProductVersion` in the model snapshot (feature 030). The migration is made with a temporary local
  tool, and the version is set back.

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on |
|---|---|---|
| Foundation | the base class with the present check on it; the message and its row in the declaration; the settings | none |
| A. Investigations | the limit, the saga, the log, the check, the deletion, their tests | Foundation |
| B. Actions | the migration, the clean-up, the cleared note, the queries, their tests | Foundation |
| C. Race test [P] | research D8 | none |
| Integration | the new integration tests, all suites, each rule undone once, the race test 10 times | A, B, C |
| Live check | quickstart.md section 3, before and after | Integration |
| Docs (FR-027) | README.md with the command and the upgrade note, CLAUDE.md, `summary.md`, a draft of the register text | Live check |

A and B share no file except the bus registration, so they can be done in either order.

## Complexity Tracking

No gate is violated, and nothing needs a justification.
