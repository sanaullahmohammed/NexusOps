# Implementation Plan: Approval Lifecycle

**Branch**: `032-approval-lifecycle` | **Date**: 2026-12-23 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/032-approval-lifecycle/spec.md`, clarified 2026-12-23.

## Summary

This closes ISSUES.md REL-3, REL-12, QUA-9 and QUA-11. Today a request for a refund or a cancellation can
wait for a decision forever, be approved months later, or stay in execution with nobody told. An approver
cannot see what is waiting, and a rejection's reason is lost. After this feature, every action ends within
a known time while the orchestrator runs, approvers have a list, and the reason is kept
([research.md](research.md)):

1. **A periodic check finds overdue actions, and the saga ends them (D1, D2).**
   - A hosted service in the orchestrator looks every 15 s for actions past their deadline, and sends the
     saga one internal message for each. The saga checks the deadline itself before it acts, so a late,
     early or repeated message does nothing.
   - One policy class computes every deadline, for the check, the saga and the list.
2. **An undecided action expires (D3, D4).**
   - The deadline is stored when the action starts waiting. After it, the action ends in the new state
     `Expired`, with one notification.
   - The approval gate checks the deadline before anything else, so a late approval can never execute, even
     if the periodic check is not working. It is answered `Expired`.
3. **A lost execution ends honestly (D5, D6).**
   - After 120 s without a result, the action ends as `RequiresReconciliation` with a new sixth reason, and
     feature 030's log, counter, notification and runbook cover it. Nothing is executed again.
   - If the real result still arrives, it replaces that record once.
   - An action stuck in validation ends as failed after 30 s (D7).
4. **Approvers get a list (D8).** `GET /api/approvals?status=pending` answers the oldest 50 waiting
   actions and the total. It marks those the caller cannot approve. The orchestrator decides that, with the
   same rule as the gate. A list that could not be read is an error, never an empty list.
5. **A rejection keeps its reason (D9).** It is stored beside the decider and added to the notification. The
   endpoint refuses one that is too long, and nothing shortens it.
6. **Signals and settings (D10, D11).** A counter of expired actions, two gauges for the waiting queue, six
   log events, and four settings that are checked at start.
7. **Principle III** was amended to 2.1.0 before this plan, because no decision comes before an expiry's
   notification (D4).
8. **Tests and a before-and-after live drill** ([quickstart.md](quickstart.md)).

Two message types are new, each with one permitted publisher, and one response type. There is no new
package, service, broker plugin or secret.

## Technical Context

**Language/Version**: C# 14 / .NET 10. There is no TypeScript change: notification-service passes any
outcome string through.

**Primary Dependencies**, all unchanged: MassTransit 8.5.13 with RabbitMQ 4.3, EF Core 10 with Npgsql,
`System.Diagnostics.Metrics` through ServiceDefaults' OpenTelemetry.

**Storage**: PostgreSQL, table `OrderActionSagaState`. Migration `AddApprovalDeadlineAndRejectionReason`
adds two nullable columns and an index ([data-model.md](data-model.md) §1). The new state is a new value of
a text column.

**Testing**:
- `NexusOps.Tests`: xUnit, MassTransit's in-memory harness and a clock the tests move; offline, without
  credentials;
- `NexusOps.IntegrationTests`: `Aspire.Hosting.Testing` with real RabbitMQ and PostgreSQL under feature 028's
  rights, on push to master only;
- every Docker test run gets a hang bound (`--blame-hang-timeout 10m`).

**Target Platform**: Local Aspire with Docker; CI on GitHub Actions.

**Project Type**: A distributed .NET service set orchestrated by Aspire.

**Performance Goals**:
- an overdue action ends within a minute of its deadline, or of the orchestrator's start (FR-002, SC-003);
- a check costs two short queries. With 300,000 ended actions, the one that finds overdue actions takes
  0.2 ms with the index, against 22 ms without (P3);
- the list answers or fails within 5 s (FR-019);
- one check sends at most 500 messages, so that a backlog cannot hold up approvals. At the default interval,
  a backlog of more than 2,000 overdue actions takes longer than a minute.

**Constraints**:
- feature 028's rights stay least-privilege (FR-031);
- every decision about an action's end is the saga's, under its optimistic concurrency and outbox (FR-004);
- `/approve` keeps its 25 s, and every leg its 5 s;
- no identity, token, credential or reason text in a new log or metric. The list shows the display name and
  the request's reason, to approvers only (FR-029);
- CI needs no new secret, and agents never read secrets.

**Scale/Scope**: 25 production files, 10 of them new, and one migration; 10 new offline test classes and
one new integration class.

No NEEDS CLARIFICATION remains.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.* Checked against version 2.1.0.

- [x] **I. Cognition/Durability boundary.** The agent, its instructions and its prompt do not change.
  Deadlines, expiry and the list are the orchestrator's.
- [x] **II. Curated tool boundaries.** No new tool. The list is an endpoint for human approvers, and a test
  checks that the agent still has exactly its nine tools.
- [x] **III. Approval-gated side effects.** Strengthened: an approval past its deadline no longer executes.
  - An expiry changes nothing in the real world. Its notification only reports that a requested action
    ended without being executed, which is the exception that version 2.1.0 added.
  - Every other notification still follows a human decision. Those of the execution limit and of a
    correction follow the approval. The validation limit sends none.
- [x] **IV. Message-driven service integration.** The list and the overdue message go over AMQP. AgentHost
  gets no database access. The new endpoint has its error queue, as feature 030 set up for all.
- [x] **V. Domain isolation.** Everything that names an order action stays in the composition layer or
  outside the core:
  - AgentHost: the approval endpoints and the bus registration;
  - WorkflowOrchestrator: the saga's folder with its migration, and the bus registration;
  - `NexusOps.Contracts`, which is outside the core.

  `AppHost.cs`, both `Program.cs` files, `NexusOps.Messaging` and `NexusOps.ServiceDefaults` do not change.
- [x] **VI. Observability first.** New logs, a counter and two gauges, exported by the saga's existing
  meter. No new service, and health checks are unchanged.

**Tech Stack.** Nothing new. The periodic check is a .NET hosted service. The durable part stays with the
MassTransit saga.

**Development Workflow.** The branch was created with `/speckit-git-feature`. The amendment documents its
motivation, and ships in this feature's pull request.

**Post-design re-check (after Phase 1):** all six gates still pass. The design adds two columns, an index,
one state, two message types, one response type, one consumer endpoint, one hosted service, one HTTP
endpoint and four settings. Nothing crosses a boundary in a new direction.

## Project Structure

### Documentation (this feature)

```text
specs/032-approval-lifecycle/
├── spec.md
├── plan.md                 # this file
├── research.md             # decisions and evidence, from the design spike and the plan's own checks
├── data-model.md           # columns, states, deadlines, the correction, contract changes
├── quickstart.md           # setup, test map, live drill
├── contracts/
│   ├── approval-endpoints.md       # the list, Expired, and the rejection reason over HTTP
│   ├── deadlines-and-outcomes.md   # every message in every state, and the exact texts
│   ├── settings-and-signals.md     # settings, logs, metrics, runbook
│   └── bus-and-upgrade.md          # message types, rights, upgrade order, rollback
├── checklists/requirements.md
└── tasks.md                # /speckit-tasks
```

### Source code (repository root)

```text
NexusOps.Contracts/
├── Dtos/OrderAction.cs                      # OrderActionDecisionOutcome + Expired = 6
├── Dtos/ReconciliationReasons.cs            # + ExecutionUnconfirmed, also in All
├── Dtos/PendingOrderAction.cs               # NEW: one item of the list, and CannotApproveReasons
├── Messages/OrderActionOverdue.cs           # NEW: the check's message to the saga
├── Messages/PendingOrderActionMessages.cs   # NEW: ListPendingOrderActions, PendingOrderActionList
├── Messages/OrderActionDecisionMessages.cs  # doc comments: where the reason goes, and Expired
├── Messages/NotificationRequested.cs        # doc comment: the outcome Expired
└── Bus/BusDeclaration.cs                    # two routes and one response type
NexusOps.WorkflowOrchestrator/
├── OrderAction/OrderActionLifecycleOptions.cs   # NEW: the settings, their validator and registration
├── OrderAction/OrderActionDeadlines.cs          # NEW: the one place that computes a deadline
├── OrderAction/OrderActionQueries.cs            # NEW: overdue, pending and backlog, over IQueryable
├── OrderAction/OrderActionReader.cs             # NEW: IOrderActionReader and its EF Core implementation
├── OrderAction/OrderActionApprovalRule.cs       # NEW: who cannot approve, for the gate and the list
├── OrderAction/OrderActionDeadlineSweep.cs      # NEW: the periodic check
├── OrderAction/PendingOrderActionsConsumer.cs   # NEW: answers the list
├── OrderAction/OrderActionSaga.cs               # the gate, Expired, both limits, the correction, late messages, the reason
├── OrderAction/OrderActionSagaState.cs          # ApprovalExpiresAt, RejectionReason
├── OrderAction/OrderActionSagaLog.cs            # six events
├── OrderAction/OrderActionMetrics.cs            # the counter and the two gauges
├── OrderAction/OrderActionDbContext.cs          # the index
├── OrderAction/OrderActionExecutionConsumer.cs  # its leg timeout becomes readable, for FR-011's test
├── OrderAction/ServiceCollectionExtensions.cs   # AddOrderActionSaga(configuration) registers all of this
├── OrderAction/Migrations/<ts>_AddApprovalDeadlineAndRejectionReason.cs   # NEW
└── Messaging/WorkflowOrchestratorBus.cs         # passes the configuration; its retry intervals get a name
NexusOps.AgentHost/
├── Messaging/AgentHostBus.cs                # ListTimeout, and the list's request client
└── Endpoints/ApprovalEndpoints.cs           # GET /api/approvals, the checks on the reason, descriptions
NexusOps.Tests/                              # quickstart.md §2
NexusOps.IntegrationTests/                   # ApprovalLifecycleTests (NEW), and the fixture's two settings and list client
README.md, CLAUDE.md                         # the Docs stream
.specify/memory/constitution.md, .specify/templates/plan-template.md   # the amendment, done
```

**Structure decision.** No new project. The saga stays the only place where an action's state changes. The
periodic check and the list only read. All of it sits in the saga's folder, where the constitution puts
domain code, and one registration call still brings everything.

## Design notes

- **Why the saga decides, and not the check.** An approval and an expiry can meet. Both go through the saga's
  optimistic concurrency and outbox, so one of them wins, and its answer, record and notification commit
  together. In the spike, 200 such pairs gave 200 consistent results (D3).
- **Order inside a handler.** As in feature 030, the saga logs and counts before it replies, so a dropped
  reply is still signalled. A retry after a conflict can repeat a log line, never a notification.
- **The first check runs at start.** The message bus may still be connecting. The send waits for it, for at
  most 5 s, and a check that fails is repeated at the next interval.
- **What reads the clock.** The policy, the saga, the gauges and the list take a `TimeProvider`.
- **FR-011's test computes the longest execution** from the leg timeout and the endpoint's retry intervals
  instead of repeating "76 s", so changing one of them without the limit fails the test. For that, both get
  a name that the test can read.
- **What stays as it is:** the timeouts and retries, feature 025's refusals and their texts, feature 030's
  five reasons, the approver's answer to a rejection, two pending actions on one order, and a decision sent
  while an action is still in validation.
- **Upgrade and rollback** are in [contracts/bus-and-upgrade.md](contracts/bus-and-upgrade.md). In short: the
  broker definitions first, then the orchestrator without overlap, then AgentHost. An expired action stays
  expired after a rollback, and can never execute.
- **What this does not solve** (D12, D17):
  - a lost execution is reported, not repaired;
  - an orchestrator that never stays up for the length of the limit never ends an executing action;
  - if the broker or the database is away for longer than the limit while the orchestrator runs, an action
    can be called unconfirmed just before its result arrives. The correction repairs the record;
  - a crash between a commit and the sending, followed by an outage longer than the message's life, loses
    one notification. The record is right.

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on | Lane (model, effort) |
|---|---|---|---|
| Foundation | the contracts; the bus rows, the rights snapshot and the `Bus/` tests; the settings, the policy, the approval rule; the columns, the index and the migration; the queries and the reader; the logs and metrics; the registration of everything. The check and the list consumer are still empty and the saga ignores the new message, so every existing test stays green | none | claude Sonnet 5.5, medium |
| A. Saga [P] | the gate, `Expired`, both limits, the correction, late messages, the rejection reason; three test classes | Foundation | claude Sonnet 5.5, high |
| B. Check and list [P] | the periodic check with its bounds and gauges; the list consumer; two test classes | Foundation | claude Sonnet 5.5, high |
| C. AgentHost [P] | the list endpoint, the checks on the reason, the descriptions; the test host, the endpoint tests and the tool-list test | Foundation | claude Sonnet 5.5, medium |
| D. Integration tests | the fixture and `ApprovalLifecycleTests`; then the whole suite | A to C integrated | claude Sonnet 5.5, high |
| Docs | README.md and CLAUDE.md, listed below; the register text for after the merge, as a draft for the user | A to C | claude Sonnet 5.5, medium |
| Live drill | **before** on `c8a253c`, **after** on the integrated branch, within 24 hours of each other | before: none; after: A to D | orchestrator, with a drill pane |

After Foundation, lanes A, B and C touch no common file: A has `OrderActionSaga.cs`, B has the check and the
consumer, and C has AgentHost. Each runs in its own worktree and delivers a patch. The orchestrator
integrates them in the order A, B, C, and runs CI's dotnet job after each.

**The Docs stream covers FR-036:**
- README.md:
  - the four sentences that say a notification always follows a decision (`:14`, `:131`, `:318`, `:399`);
  - the approval endpoints, now three (`:243`), with the list and the rejection reason;
  - the states, now seven, and what ends the wait for a decision (`:374`, `:390`), with the answer `Expired`;
  - the runbook: the new reason with its warning about fixing by hand, query 2, and the row that says
    nothing expires (`:432`);
  - a table of the `OrderAction` settings, and the upgrade section with its order and the first start.
- CLAUDE.md: the architecture sentence (`:22`), Current Build State, Configuration with the settings and the
  reconciliation bullets (`:331`), and tension 5's list of domain-bound code.

## Complexity Tracking

No gate is violated. Four additions are recorded for visibility, not as violations:

| Addition | Why needed | Simpler alternative rejected because |
|---|---|---|
| A periodic check instead of scheduled messages | it also ends actions that were already stuck, and those a crash strands (D1) | a scheduler needs a package, tables and an endpoint, and still a check for the old actions. The broker's own delays do not reach them either |
| An index on (`CurrentState`, `RequestedAt`) | ended actions are never deleted, and the check runs every few seconds | without it the query reads the whole table: 22 ms at 300,000 rows, and growing (P3) |
| `IOrderActionReader`, an interface with one implementation | FR-027 asks for proof that the check recovers from a database outage | without it, that could only be tested on Docker. `ISessionListStore` is the precedent |
| One automatic correction of a recorded outcome | the limit records the lack of a result, and a real one can still arrive (Clarifications) | keeping the first record would leave a known-wrong outcome beside the truth |
