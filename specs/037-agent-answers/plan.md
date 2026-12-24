# Implementation Plan: Agent Answers

**Branch**: `037-agent-answers` | **Date**: 2026-12-23 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/037-agent-answers/spec.md`, clarified 2026-12-23.

## Summary

This closes ISSUES.md QUA-13, QUA-1, QUA-6, QUA-2 and QUA-10 ([research.md](research.md)):

1. **Orders by status (D4).** `GET /orders?status=` in order-service and a tenth, read-only tool,
   `list_orders_by_status`. Without a status it lists all orders. At most 50, with the total.
2. **Results as data (D1, D2).** One wrapper around the model client marks every tool result and tool error with a random
   ID. No tool can be forgotten, and nothing else in the system sees the marker.
3. **Pending requests as data (D3).** The chat response lists the refunds and cancellations requested in the turn, read
   from the tools' results.
4. **Checked answers (D6).** Text rules in the evaluation check what the agent says about a pending request, a failed
   request and an incomplete investigation. They catch the usual wordings, not every one, so the report prints those
   answers for a person to read.
5. **A harder evaluation (D5, D7).** 59 cases instead of 24, some with several turns, a baseline to compare with,
   and a wait when the chat limit refuses. Fixtures in the domain services, off by default, produce an incomplete
   investigation and a hostile product description.
6. **Live runs (D9, D11 to D13):** the old agent, the new one, and three with weakened instructions.
7. **The Responses API (D12), added on 2026-12-24.** The model refuses tools with reasoning on Chat Completions.

There is no new service, message type, bus right, migration or secret. One package is replaced: `OpenAI` 2.15.0, already present
as a dependency, takes the place of `Azure.AI.OpenAI` 2.1.0. One optional setting is new, `AzureAI:ReasoningEffort`.

## Technical Context

**Language/Version**: C# 14 / .NET 10. No TypeScript change.

**Primary Dependencies**: Microsoft.Agents.AI 1.29.0 and MassTransit 8.5.13, unchanged. OpenAI 2.15.0 replaces Azure.AI.OpenAI 2.1.0 (D12).

**Storage**: none. The baseline is a JSON file in the repository.

**Testing**: `NexusOps.Tests` (xUnit, offline), `--validate-only` in CI, and live runs with the maintainer's token. The
integration suite gets no new test.

**Target Platform**: Local Aspire with Docker; CI on GitHub Actions.

**Project Type**: A distributed .NET service set orchestrated by Aspire.

**Performance Goals**: a full evaluation uses fewer than 500,000 tokens (FR-025), expected about 300,000 to 360,000 (D8).

**Constraints**:
- CI needs no model, credential or network (FR-027);
- present clients of the chat keep working (FR-014);
- the chat service never changes an answer (FR-014a);
- no token, identity or credential in a report, log or file. The baseline holds only the model name that the maintainer
  types.

**Scale/Scope**: 11 new and 28 changed production source files, 11 new test classes.

No NEEDS CLARIFICATION remains.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.* Checked against version 2.1.0. Version 2.1.1 (2026-12-24) names the client of research D12.

- [x] **I. Cognition/Durability boundary.** No change to the orchestrator. The marking and the instructions stay in
  AgentHost.
- [x] **II. Curated tool boundaries.** The new tool is defined in `NexusOps.Contracts`, on the Direct Path. It is not a raw
  `GET /orders` passthrough: it has a purpose, five fields, a limit and a total (D4).
- [x] **III. Approval-gated side effects.** Strengthened: the rule that the agent never claims completion is now checked.
  The new tool only reads. No path to a mutation is added.
- [x] **IV. Message-driven integration.** No change. The fixture answers over the existing messages.
- [x] **V. Domain isolation.** The tool, the reader of pending requests and the instructions are in AgentHost's
  composition layer. The marking client, `AgentService` and `ChatEndpoints` name no domain concept. The DTOs, fixtures and
  cases are outside the core.
- [x] **VI. Observability first.** No new service. The existing logs and metrics cover the new tool. A service with
  fixtures switched on says so in its log.

**Tech Stack.** The provider stays Azure AI Foundry. The client changes (D12), which constitution 2.1.1 names.

**Development Workflow.** The branch was created with `/speckit-git-feature`.

**Post-design re-check (after Phase 1):** all six gates still pass.

## Project Structure

### Documentation (this feature)

```text
specs/037-agent-answers/
├── spec.md, plan.md, research.md, data-model.md, quickstart.md
├── contracts/
│   ├── order-listing.md               # endpoint, tool, routing
│   ├── chat-response-and-marking.md   # pendingApprovals, the marker and its rule
│   └── evaluation.md                  # flags, exit codes, answer rules, report
├── checklists/requirements.md, operations.md
└── tasks.md                           # /speckit-tasks
```

### Source code (repository root)

```text
NexusOps.Contracts/
├── ToolNames.cs                       # + the tenth tool
├── OrderStatusNames.cs                # NEW
├── EvaluationFixtureData.cs           # NEW
├── Dtos/OrderListing.cs               # NEW: OrderListing, OrderListItem
└── Dtos/PendingApproval.cs            # NEW
NexusOps.OrderService/
├── Listing/OrderListingSelector.cs    # NEW: filter, sort, limit, total
├── Endpoints/OrderEndpoints.cs        # GET /orders, and the fixture order in the lookup
├── Consumers/RequestOrderFindingConsumer.cs, Data/OrderStore.cs, Program.cs   # the fixture order
NexusOps.InventoryService/
└── Consumers/RequestInventoryFindingConsumer.cs, Program.cs                   # the unavailable fixture item
NexusOps.ProductService/
└── Data/ProductStore.cs, Endpoints/, Consumers/, Program.cs                   # two fixture products
NexusOps.AgentHost/
├── Services/ToolDataMarkingChatClient.cs   # NEW: the marking and its rule
├── Services/IPendingApprovalReader.cs      # NEW
├── Services/IAgentService.cs, AgentService.cs   # ChatTurnResult
├── Extensions/AgentServiceExtensions.cs    # clientFactory, and the appended rule
├── Endpoints/ChatEndpoints.cs              # pendingApprovals
├── Tools/OrderActionApprovalReader.cs      # NEW
├── Tools/OrderTools.cs, ToolHandlerExtensions.cs   # the tool
└── Configuration/AzureAIOptions.cs         # routing, incomplete lists, saying which reading was chosen
NexusOps.Evaluation/
├── AnswerChecks/AnswerRules.cs             # NEW
├── Baseline.cs, RunVerdict.cs              # NEW
├── EvaluationCase.cs, DatasetValidator.cs, ToolCatalog.cs, LiveRunner.cs, LiveEvaluation.cs, ConsoleReport.cs,
│   CliOptions.cs, Program.cs
└── Data/eval-cases.json, Data/baseline.json   # the baseline comes from the "after" run
NexusOps.Tests/                             # quickstart.md section 2
README.md, CLAUDE.md
```

**Structure decision.** No new project. `AppHost.cs` does not change: the services inherit the fixtures' setting from the
shell that starts the AppHost, as `ChatGuardrails__*` did in feature 018's drill.

## Design notes

- **Both ways of calling the model are marked.** The chat uses the plain call. The wrapper also covers the streaming call,
  so that a later change to streaming cannot lose the marking.
- **The marking test uses the real registration.** It goes through every registered tool. A tool added later is covered
  without a change to the test (FR-018).
- **The rule is appended, not part of the default instructions.** Otherwise an override would remove it (D2).
- **Safety does not depend on the author of a case.** Which rules apply follows from the response, and a request tool that
  was not expected is always a failure (D6, D7).
- **Order of work in the evaluation.** The answer rules and their examples come first. The "before" run then adds real
  answers, and a wrong verdict on one of them is fixed before the "after" run.
- **Rollback.** Every part can be reverted alone, with one exception. **With a model that refuses tools on Chat Completions, such as
  `gpt-6-luna`, an AgentHost from before D12 answers every chat with a 500.** Go back to a model that accepts them first. A client that reads `pendingApprovals` must accept that it is missing.

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on |
|---|---|---|
| Foundation | the Contracts files, with their tests | none |
| A. Services [P] | the listing, and the fixtures in three services | Foundation |
| B. AgentHost [P] | the tool, the instructions, the marking, the pending list | Foundation |
| C. Evaluation [P] | rules, case format, runner, baseline, report, the new cases | Foundation |
| Integration | A to C together, CI's dotnet job, the integration suite once | A, B, C |
| Live runs | before, after, weakened, and the checks by hand | Integration, the maintainer's token |
| Docs | README.md, CLAUDE.md, `summary.md`, and a draft of the register text | Live runs |

A, B and C touch no common production file. In `NexusOps.Tests`, A owns `Orders/`, `Inventory/` and `Products/`, B owns
`Tools/`, `AgentHost/` and `Sessions/`, and C owns `Evaluation/`.

**Docs cover FR-029:** README.md's example queries, the chat response (`:230`), and the Evaluation section (`:594` to `:644`,
with the workaround for the chat limit removed); CLAUDE.md's Current Build State, the tool counts, the tests' description and
the Configuration section. Records of earlier features stay as they are.

## Complexity Tracking

No gate is violated. Three additions are recorded for visibility:

| Addition | Why needed | Simpler alternative rejected because |
|---|---|---|
| A fixture setting in three services | FR-020 needs an incomplete investigation and a hostile text on purpose, repeatably (D5) | stopping containers makes the evaluation control the stack; permanent rows would show in demos |
| `IPendingApprovalReader`, an interface with one implementation | keeps the domain out of `AgentService` (Principle V) | calling the reader directly would put order code in the core |
| A baseline file with fingerprints | an edited case must not be compared with its old result (FR-021) | comparing by ID alone would hide the edit |
