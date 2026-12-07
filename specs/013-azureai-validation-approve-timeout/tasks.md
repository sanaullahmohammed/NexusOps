# Tasks: Fail-Fast Azure AI Configuration and Honest Approval Timeout

**Input**: Design documents from `/specs/013-azureai-validation-approve-timeout/`
**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/, quickstart.md
**Tests**: Required by FR-011 — all credential-free and offline.
**Commits**: none — the user commits manually (skip all `speckit.git.commit` hooks).

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

## Phase 1: Setup

- [X] T001 Record baseline: run `dotnet test NexusOps.deployable.slnf` and note the passing count (CLAUDE.md says 174) for the before/after report; create folder `NexusOps.Tests/AgentHost/`

---

## Phase 2: Foundational

*None — the three stories touch different files and are independent.*

---

## Phase 3: User Story 1 — Misconfigured agent service refuses to start (P1) 🎯 MVP

**Goal**: AgentHost fails at startup naming every invalid Azure AI setting.
**Independent Test**: validator tests + host-start test pass offline; live run exits at startup.

### Tests (write first, expect failure)

- [X] T002 [P] [US1] Create `NexusOps.Tests/AgentHost/AzureAIOptionsValidationTests.cs` (pattern: `NexusOps.Tests/Sessions/SessionConfigurationTests.cs`): theory covering each key missing / whitespace / `<…>` placeholder; Endpoint non-URL, relative, `ftp://`, `file://` rejected, `http://`/`https://` accepted; all-invalid reports all three keys in one `OptionsValidationException`; failure text never contains the ApiKey value; valid set passes; `AZURE_AI_FOUNDRY_API_KEY` fallback fills a missing and a placeholder ApiKey; placeholder fallback value still fails; a value with `<` only mid-string is accepted
- [X] T003 [P] [US1] Create `NexusOps.Tests/AgentHost/AzureAITestHost.cs` (hermetic: `Host.CreateEmptyApplicationBuilder` with `DisableDefaults`, in-memory config only — the dev machine has `AZURE_AI_FOUNDRY_API_KEY` set) and `NexusOps.Tests/AgentHost/AgentServicesStartupTests.cs`: `Host.CreateApplicationBuilder` + `AddAgentServices(config)` with in-memory config; `StartAsync` throws `OptionsValidationException` naming the offending keys for empty and placeholder config; starts and stops cleanly for a valid dummy config (proves `ValidateOnStart` is wired, D5)

### Implementation

- [X] T004 [US1] Create `NexusOps.AgentHost/Configuration/AzureAIOptionsValidator.cs`: `IValidateOptions<AzureAIOptions>`, placeholder rule per research D2 (trim, starts `<` and ends `>`), Endpoint absolute http(s), collect all failures, messages per `contracts/azureai-settings.md`, never echo ApiKey; expose the missing/placeholder check for reuse by T005
- [X] T005 [US1] Edit `NexusOps.AgentHost/Extensions/AgentServiceExtensions.cs`: switch to `AddOptions<AzureAIOptions>().Configure(...).ValidateOnStart()` plus singleton `IValidateOptions<AzureAIOptions>`; fallback to `AZURE_AI_FOUNDRY_API_KEY` when ApiKey is missing per D2/D3 (not only the literal `<your-api-key>`); delete the three `IsNullOrWhiteSpace` guards in the `AzureOpenAIClient` factory (FR-006)
- [X] T006 [US1] Run T002/T003 until green; confirm `NexusOps.AgentHost/Program.cs` needs no change (it already calls `AddAgentServices`)

**Checkpoint**: US1 independently complete.

---

## Phase 4: User Story 2 — Approval timeout stops claiming "recorded" (P1)

**Goal**: `/approve` 504 says the outcome could not be confirmed and retry is safe, with no promise that a retry returns the outcome.
**Independent Test**: endpoint tests for both 504s pass offline.

### Tests

- [X] T007 [P] [US2] Create `NexusOps.Tests/AgentHost/ApprovalTimeoutTests.cs` per research D6: `WebApplication` on loopback port 0 mapping `MapApprovalEndpoints()`, MassTransit in-memory harness, request clients with short timeouts and no consumer → real `RequestTimeoutException`; assert `/approve` and `/reject` both return 504 `application/problem+json`; approve detail contains "could not be confirmed" and "safe to retry", does NOT contain "recorded", and does not claim a retry returns the outcome; reject wording pinned unchanged (fails against current approve wording)

### Implementation

- [X] T008 [US2] Edit `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`: replace approve 504 title/detail per `contracts/approval-timeout-responses.md`; rewrite the misleading catch comment (request may expire unread — TimeToLive defaults to the timeout — leaving the saga `AwaitingApproval`; or may have been applied with execution still running; either way unconfirmed; a retry answers `AlreadyDecided`, with `ExecutionOutcome` only once execution has finished); keep reject untouched
- [X] T009 [US2] Run T007 until green

**Checkpoint**: US2 independently complete.

---

## Phase 5: User Story 3 — Every setup surface prescribes all three settings (P2)

**Goal**: no setup text suggests Endpoint/DeploymentName can stay placeholders.
**Independent Test**: read each surface; Evaluation tests still green.

- [X] T010 [P] [US3] Edit `NexusOps.Evaluation/ConsoleReport.cs` `WriteSkipped`: step 1 sets all three (`AzureAI:Endpoint`, `AzureAI:DeploymentName`, `AzureAI:ApiKey` via `dotnet user-secrets` or `AzureAI__*` env vars) and notes AgentHost now refuses to start without them; check `NexusOps.Tests/Evaluation/` for any assertion on the banner text and update it
- [X] T011 [P] [US3] Edit `CLAUDE.md` "Running the Application": prescribe all three settings (user-secrets and `AzureAI__*` env forms); remove "Endpoint and DeploymentName may live in appsettings"; state the fail-fast behaviour and the AppHost side effect
- [X] T012 [P] [US3] Edit `CLAUDE.md` "Configuration": list all three as required, with env forms and the `AZURE_AI_FOUNDRY_API_KEY` fallback, placeholder = missing, Endpoint http(s)
- [X] T013 [P] [US3] Edit `CLAUDE.md` "Azure AI credentials in CI": remove the false "contains a placeholder API key" claim (the file holds only Endpoint/DeploymentName placeholders); state that `ValidateOnStart` would fail a started host, but CI never starts it
- [X] T014 [P] [US3] Edit `README.md` §2 (setup): keep all three settings, add the `AzureAI__Endpoint` / `AzureAI__DeploymentName` / `AzureAI__ApiKey` forms and the fail-fast behaviour; do not touch "Key Design Decisions"
- [X] T015 [US3] Verify, do not rewrite, the three pre-existing claims (`CLAUDE.md:68`, `ROADMAP.md:67`, `NexusOps.IntegrationTests/WorkflowOrchestratorFixture.cs:21`) — confirmed true by T018's live check (FR-013)

**Checkpoint**: all stories complete.

---

## Phase 6: Polish & verification

- [X] T016 `dotnet build NexusOps.deployable.slnf` and `dotnet test NexusOps.deployable.slnf` — all green; before 174, after **200** (26 new, after round-1 review added 2 endpoint cases)
- [X] T017 `dotnet build NexusOps.IntegrationTests` (compile-only)
- [X] T018 Live fail-fast check per `quickstart.md`, no real credentials: Production env with AzureAI absent, and Development with `AzureAI__Endpoint="<your-endpoint>"` (dummy `ConnectionStrings__redis`/`__rabbitmq`); record exact commands and output (see `_handoff/013-summary.md`; plus the orchestrator's positive Development run — real user secrets + inherited fallback variable, dummy redis/rabbitmq, 127.0.0.1:5199 — "Application started", `GET /health` 200 `{"status":"healthy"}`, no values printed; FR-012/SC-002 evidence)
- [X] T019 Add one concise feature-013 bullet at the top of CLAUDE.md "Current Build State → Implemented" (far shorter than existing ones); do not edit Project Overview, 005/006 bullets, Key Design Decisions, or Flagged Constitution Tensions
- [X] T020 Tick completed tasks here; write `/home/sleipnir/projects/NexusOps.worktrees/_handoff/013-summary.md` (files changed, test counts, live-check transcript, deviations, unverified items)

---

## Dependencies & Execution Order

- T001 first. US1 (T002–T006), US2 (T007–T009), US3 (T010–T014) are independent of each other; within a story, tests precede implementation.
- T010–T014 touch distinct files → parallel. T004 before T005.
- T015 and T018 depend on US1 being done; T016–T020 last.

## Parallel Example

```text
T002, T003, T007 together (distinct new test files)
T010, T011 (CLAUDE.md; T012/T013 edit the same file → sequential after it), T014
```
(T011–T013 edit the same file, so run them sequentially; `[P]` marks them parallel only relative to other files.)

## Implementation Strategy

MVP = US1 (fail-fast). Then US2, then US3 text. Stop after Phase 6 for the checkpoint report.
