# Quickstart: Investigation Lifecycle and Old Records

## 1. Setup

- Nothing has to be configured. There is no new package, project or secret.
- **Offline:** `dotnet test NexusOps.deployable.slnf` (baseline at `8881212`: 1303 of 1303).
- **Integration suite:** `dotnet test NexusOps.IntegrationTests --blame-hang-timeout 10m` (baseline 35 of 35). Nothing else may run beside it, except
  in the check of SC-008. The fixture sets both `CleanupIntervalSeconds` to 2, `OrderInvestigation__SweepIntervalSeconds` to 1 and
  `OrderInvestigation__TimeLimitSeconds` to 30.
- Restore `frontend/package-lock.json` after every AppHost or integration run.

## 2. Test map

| Requirement | Test | Asserts |
|---|---|---|
| FR-001 to FR-003, FR-007, FR-008 | `WorkflowOrchestrator/OrderInvestigationLimitTests` (new) | the limit for each combination of missing reports; not before it; counted from the later of both starts; no answer; late reports; a message for an unknown or ended investigation |
| FR-004 to FR-006 | the same file | one start line and one end line with every value and level; no customer or content in any line |
| FR-001, FR-019, FR-021 | `WorkflowOrchestrator/OrderInvestigationSweepTests` (new) | one message for each overdue investigation; a failure is logged and the next check works |
| FR-009, FR-010, FR-013, FR-014 | `WorkflowOrchestrator/RetentionQueriesTests` (new) | the due expressions over every state, outcome, note and age, one second before and at the limit |
| FR-010, research D1 | `WorkflowOrchestrator/RetentionSqlTests` (new) | the two statements that remove data, captured without a database: exactly the eight columns, every condition repeated |
| FR-019 to FR-021 | `WorkflowOrchestrator/CleanupTests` (new) | portions until nothing is left; the number in the log; a failure or a hang; never faster than set |
| FR-012 | `WorkflowOrchestrator/OrderActionSagaTests` (changed) | the same answer with and without personal data, for each kind of ended action |
| FR-018 | `WorkflowOrchestrator/OrderActionExecutionLimitTests` (changed) | a correction clears the note |
| FR-022 | `WorkflowOrchestrator/…OptionsValidationTests` (changed and new) | each key at and beyond its limits; all bad keys named |
| FR-021, research D5 | `WorkflowOrchestrator/OrderActionDeadlineSweepTests` (**unchanged**) | the move to the base class changed nothing |
| bus | `Bus/…` and the rights snapshot (changed) | one more name for `workflow-orchestrator` only |
| FR-001, FR-009 to FR-018 with real services | `NexusOps.IntegrationTests/RecordLifecycleTests` (new) | a stuck investigation ends; old rows are cleaned and young, open or unreconciled ones are not; README.md's command, read from the file; a late result that meets the clean-up (research S1) |
| FR-023 | `NexusOps.IntegrationTests/ApprovalLifecycleTests` (changed) | research D8 |

Each rule is undone once, and at least one test must fail: the repeated conditions of D1, the exception for open reconciliations, the note's
time, the cleared note, the later of both starts, `TimedOut` for missing sources, `PersonalDataRemovedAt`, and each of the eight columns.

**SC-008:** the race test runs 10 times, 5 of them beside a program that keeps all processors busy.

## 3. Live check (FR-026; no chat token, no Azure tokens)

The real AppHost in a separate worktree with its own volumes, first at `8881212`, then with this branch on the same volumes. Requests and
decisions go over the bus, as in feature 039's check. In step 1, the report is lost by setting the record of a real, finished investigation back to
`Investigating` without its product report. Step 2 uses the default settings. From step 5 on, both clean-up intervals are 10 seconds.

| Step | Before | After |
|---|---|---|
| **1** three investigations: complete, a source stopped, a report lost | the third stays open; the log says nothing | all end; the log says how (SC-001, SC-002) |
| **2** one action of each kind, ended 31 and 29 days ago (times set in the database) | complete | the older ones are cleaned at the first start, the younger ones not (SC-003) |
| **3** a second decision on each of them | noted | the same answers (SC-004) |
| **4** investigations that ended 8 and 6 days ago | stay | the older ones are deleted (SC-005) |
| **5** an action that needs reconciliation, 31 days old | listed | stays complete; noted with README.md's command; leaves the list; is cleaned after its time (SC-007) |
| **6** an action that waits across the upgrade | – | approved and executed (SC-009) |
| **7** 100,000 old actions, with a refund requested and approved meanwhile | – | at most one second slower (SC-006) |
| **8** the old version on the upgraded database and broker | – | starts and answers (FR-025) |

The drill prints no password. It reads a connection string only from `/proc/<pid>/environ` into a variable that is not shown.
