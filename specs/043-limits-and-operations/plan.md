# Implementation Plan: Limits and Operations

**Branch**: `043-limits-and-operations` | **Date**: 2026-12-24 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/043-limits-and-operations/spec.md`, clarified 2026-12-24.

## Summary

This closes ISSUES.md SEC-7, REL-6, QUA-3, QUA-8 and SEC-10 ([research.md](research.md)):

1. **A share for each caller (D1, D2).** The daily count is kept a second time for each caller, by the same script. The share is checked beside the
   shared budget.
2. **Model failures (D5 to D7).** A small client around the model's client sees every call. It names the kind of failure, keeps the state for the
   health answer, and ends a call after 45 seconds.
3. **Timeouts (D8).** Two groups of settings replace eight constants. The steps' group is given to both services, and each checks its relations.
4. **The count (D3, D4).** Redis saves every second instead of every minute, and connects in the background at the start.
5. **Another identity provider (D9).** The approval gate refuses a requester from another issuer. README.md gets a procedure.

There is no migration, message, package, project or participant. One enum value and one text value travel on the bus.

**The trials changed the design in four places.** The lost count comes from how Aspire stops Redis (D3). A model that never answers is never
reported today (D6). An answer that the provider marks as failed reaches the caller as an empty success (D5). And with Redis down at the start, the
first chat waits up to 15 seconds (D4).

## Technical Context

**Language/Version**: C# 14 / .NET 10.

**Primary Dependencies**: Microsoft.Agents.AI and the OpenAI package (`ResponsesClient`), StackExchange.Redis, MassTransit 8.5.13, Aspire 13.6.5, all
unchanged.

**Storage**: Redis, one more hash per caller and day. PostgreSQL does not change.

**Testing**: `NexusOps.Tests` (xUnit, no containers), `NexusOps.IntegrationTests`, and a live check with the real AppHost and a stand-in for the model.

**Target Platform**: Local Aspire with Docker; CI on GitHub Actions.

**Project Type**: A distributed .NET service set with one Node.js service, orchestrated by Aspire.

**Performance Goals**: less than 50 ms more before the first model call (SC-009). The share costs one extra write to Redis, sent together with the
present one, and at most one read per caller every 10 seconds.

**Constraints**:
- the health answer never makes AgentHost not ready (FR-012);
- no log line, metric or key holds the prompt, the provider's text, a name or an identity;
- no existing installation needs a new setting (FR-024).

**Scale/Scope**: about 10 new and 20 changed production files, 7 new and about 16 changed test files.

No NEEDS CLARIFICATION remains.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.* Checked against version 2.1.1.

- [x] **I. Cognition/Durability boundary.** The agent's work does not change. The approval rule stays in the orchestrator.
- [x] **II. Curated tool boundaries.** No tool is added or changed. Only the waits of three tools become settings.
- [x] **III. Approval-gated side effects.** Strengthened: a change of provider can no longer make a requester their own approver.
- [x] **IV. Message-driven integration.** No new message or call between services. Shared settings replace the question "how long do you need?" (D8).
- [x] **V. Domain isolation.** The count, the model's state and its health name no domain concept. The settings that name investigations and
  approvals are in the bus registration, the contracts and the saga folders, which are parts of the composition layer.
- [x] **VI. Observability first.** Two new log events, one new meter, and a health answer that tells the truth. The AppHost's health checks do not change.

**Tech Stack.** Unchanged. **Development Workflow.** The branch was created with the script of `/speckit-git-feature`.

**Post-design re-check (after Phase 1):** all six gates still pass.

## Project Structure

### Documentation (this feature)

```text
specs/043-limits-and-operations/
├── spec.md, plan.md, research.md, data-model.md, quickstart.md
├── contracts/
│   ├── settings-and-signals.md   # settings, relations, refusal, log, metrics, health
│   └── approval-and-upgrade.md   # the approval gate, the procedure, upgrade and rollback
├── checklists/requirements.md
└── tasks.md                      # /speckit-tasks
```

### Source code (repository root)

```text
NexusOps.AgentHost/
├── Guardrails/
│   ├── DailyTokenBudget.cs, IDailyTokenBudget.cs    # one count for all, one for each caller; republishes after a loss
│   ├── TallyCount.cs                                # NEW: mine, confirmed, others, taken out of DailyTokenBudget
│   ├── TallyWarmUp.cs                               # NEW: hosted service, connects and writes once in the background
│   ├── RedisTokenTallyStore.cs, ITokenTallyStore.cs # the key of a caller; the value found before the write
│   └── ChatGuardrailFilter.cs, …Options.cs, …OptionsValidator.cs, …Metrics.cs, …ServiceExtensions.cs
├── Model/
│   ├── ModelFailure.cs                              # NEW: the kinds, and the only place that classes an exception
│   ├── ModelCallException.cs                        # NEW: kind and status, never the provider's text
│   ├── ModelWatchingChatClient.cs                   # NEW: around the model's client: the time limit, the class, the state
│   ├── ModelState.cs                                # NEW: last failure, and the health check that reads it
│   └── ModelSignals.cs                              # NEW: log events and meter
├── Services/
│   ├── RedisConnection.cs                           # NEW: the connection, awaited instead of blocked on
│   ├── RedisSessionListStore.cs                     # uses it
│   └── AgentService.cs                              # passes the caller to the count; logs a model failure
├── Messaging/AgentHostBus.cs, RequestTimeoutOptions.cs (NEW)
├── Tools/OrderTools.cs, Endpoints/ApprovalEndpoints.cs, Extensions/AgentServiceExtensions.cs, Configuration/, Program.cs
NexusOps.Contracts/
├── Configuration/StepTimeoutOptions.cs              # NEW: three values and their ranges
└── Dtos/OrderAction.cs, PendingOrderAction.cs       # value 7, other_provider
NexusOps.Messaging/BoundedRequest.cs                 # hands its bound to MassTransit too
NexusOps.WorkflowOrchestrator/
├── OrderAction/                                     # the rule, the saga's reply, two consumers, two relations
└── OrderInvestigation/                              # one consumer, one relation
NexusOps.Evaluation/CliOptions.cs, LiveRunner.cs     # --chat-timeout
NexusOps.AppHost/AppHost.cs                          # one line: a snapshot every second
README.md, CLAUDE.md
```

**Structure decision.** No new project. The folder `Model/` in AgentHost holds what is about the model as a dependency and names no domain concept.

## Design notes

- **Never log the exception of a model call.** Its text quotes the provider, and the provider can quote the prompt (D5). `ModelCallException`
  carries only the kind and the status. A test searches every captured line.
- **Never switch Redis to the append-only file by adding the argument.** Over existing data it starts empty (D3). A comment in `AppHost.cs` says so.
- **The relations use the longest single run, without the message's repeats.** With repeats, today's valid value of 30 seconds for
  `OrderAction:ExecutionTimeoutSeconds` would stop the start (D8).
- **`GetBoundedResponse` becomes the only place that sets a request's time.** The clients are then registered without one, so no setting is read before
  it was checked.
- **Test doubles of `IDailyTokenBudget` and `ITokenTallyStore` change,** because both take the caller now. `DailyTokenBudgetTests` keeps its
  assertions, which proves that the shared budget did not change.

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on |
|---|---|---|
| Foundation | `StepTimeoutOptions`, the enum values, `GetBoundedResponse` | none |
| A. Count | the share, the count per caller, the connection, the quiet start, the snapshot | none |
| B. Model | the watching client, the state, the signals, the health | A for `AgentService.cs` |
| C. Timeouts | both groups, their use, the relations, the evaluation's option | Foundation |
| D. Provider | the rule, the reply, the endpoint, the list | Foundation |
| Integration | the new integration tests, all suites, each rule undone once | A to D |
| Live check | quickstart.md section 3, before and after | Integration |
| Docs (FR-023, FR-027) | README.md with the procedure and the runbook, CLAUDE.md, `summary.md`, a draft of the register text | Live check |

## Complexity Tracking

No gate is violated, and nothing needs a justification.
