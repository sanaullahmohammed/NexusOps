---

description: "Task list for feature 043, limits and operations"
---

# Tasks: Limits and Operations

**Input**: Design documents from `/specs/043-limits-and-operations/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required (quickstart.md section 2). Within each story, write the tests first and see them fail. Tests in `NexusOps.Tests` run without
a container or credentials and use a clock that the test moves.

D-numbers refer to [research.md](research.md). Copy names, texts and numbers from the contracts exactly.

**Organization**: by user story. Nothing is needed by all stories, so the plan's Foundation is split over the stories that use it:

| Plan stream | Where |
|---|---|
| Foundation | US3 (T015, T016), US5 (T029) |
| A. Count | US1 (T002 to T006), US4 (T022 to T026) |
| B. Model | US2 (T007 to T013) |
| C. Timeouts | US3 (T014 to T021) |
| D. Provider | US5 (T027 to T030) |
| Integration | Phase 7 (T031 to T034) |
| Live check | Phase 8 (T035 to T038) |
| Docs | Phase 8 (T036), Phase 9 (T039 to T041) |

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an unfinished task)
- **[Story]**: US1 to US5, as in spec.md. Only the five story phases carry it.

## Standing rules for every task

- **Nothing is committed or pushed** without the maintainer's word.
- **Never run `dotnet user-secrets` or `dotnet user-jwts`.** Never read `secrets.json`, a user-secrets directory or `~/.nexusops-drill/`. The live
  check makes its own signing keys. Only its script reads a connection string, from `/proc/<pid>/environ` into a variable that is never shown.
- **No password, key, token or connection string** in a tracked file, log excerpt or summary. **No call to the real model.**
- **Every Docker test run** gets `--blame-hang-timeout 10m`, and nothing else runs beside it. After every AppHost or integration run:
  `git checkout -- frontend/package-lock.json`. Never commit that file, or `.vscode/`.
- **The maintainer's own volumes and the `watchdog-*` containers** are left alone. The live check has its own worktree and volumes.
- **These do not change:** `NexusOps.ServiceDefaults/` (corrected during T017: it gets one new file, `ValidatedOptions.cs`, which both hosts use), the three domain services, `notification-service/`, `frontend/`, `NexusOps.Contracts/Bus/`, every
  existing message, both database schemas, every `.csproj` and `appsettings*.json`, the agent's instructions, `ISSUES.md`. No package is added.
- **Existing tests** change only where a task says so, or where a constructor or method gets a new argument. No assertion is weakened.
- **Never log the exception of a model call** (D5). **Never switch Redis to the append-only file by an argument** (D3).

---

## Phase 1: Setup

- [X] T001 Confirm the starting point at `0817813`: a Release build of `NexusOps.deployable.slnf`, and 1397 of 1397 offline tests with
  `_handoff/lanes-common/test-shards.sh`.

---

## Phase 2: User Story 1 - One caller cannot lock out the others (Priority: P1) 🎯 MVP

**Goal**: a caller above their share is refused, and nobody else is.

**Independent test**: two callers with small limits on the loopback host.

### Tests (write first)

- [X] T002 [P] [US1] `NexusOps.Tests/AgentHost/ChatGuardrails/ChatGuardrailOptionsValidationTests.cs`: without a setting the share is half of `DailyTokenLimit`, whatever that is, and at
  least 1; 0, a negative number, text, and more than `DailyTokenLimit` stop the start and name the key. The default share is above 368,946 (FR-025).
- [X] T003 [P] [US1] `NexusOps.Tests/AgentHost/ChatGuardrails/CallerShareTests.cs` (new), over a stand-in for the store that keeps values like the script:
  - alice is exhausted at her share, bob is not; failed, cancelled and unreported chats count for her;
  - two instances add up; a new instance on the same day reads her use before the first chat; a new UTC day starts at 0;
  - an outage: each instance goes on counting for each caller, and writes all callers' counts when the store is back;
  - a store that lost its data: the next write puts back the shared count and every caller's count of this instance (D2), without holding up the chat. Two
    charges that overlap are not taken for a loss;
  - one failed write of the two gives one `tally_degraded`, not a change back and forth;
  - replies out of order never lower a count; a chat that ends after midnight counts for the new day, as in the shared count, and a reply that arrives late changes
    nothing in it;
  - all keys and fields, every log line and every metric tag of the run hold no name, issuer or subject (FR-007).
- [X] T004 [P] [US1] `NexusOps.Tests/AgentHost/ChatGuardrails/DailyBudgetEndpointTests.cs`: both refusals word for word with `Retry-After`; the shared one wins if both apply; no call of the
  agent; the metric's tag and the log's guardrail are `caller_daily_budget`; ending a conversation still works. Approvals share no filter with the chat group: assert it on
  the endpoints' metadata.

### Implementation

- [X] T005 [US1] The count, in `NexusOps.AgentHost/Guardrails/`: create `TallyCount.cs` (mine, confirmed, others, refreshed at) and use it in `DailyTokenBudget.cs` for the shared count and for each
  caller. `IDailyTokenBudget.cs` takes the `SessionOwner` in `RefreshIfStaleAsync` and `RecordAsync`, and gets `IsCallerExhausted`. `ITokenTallyStore.cs` and `RedisTokenTallyStore.cs` take
  an optional owner for the key, and return the value found before the write (data-model.md). The two writes of a charge, and the two reads at the start of a chat, run together under one limit of 250 ms and give one result (D1).
  `NexusOps.Tests/AgentHost/ChatGuardrails/DailyTokenBudgetTests.cs` changes only by the new argument.
- [X] T006 [US1] The refusal: `PerCallerDailyTokenLimit` in `NexusOps.AgentHost/Guardrails/ChatGuardrailOptions.cs` and its validator, `ChatGuardrailMetrics.cs`, `ChatGuardrailFilter.cs` (the caller
  from `CallerIdentityFactory`), the caller in `NexusOps.AgentHost/Services/AgentService.cs`, and the description in `NexusOps.AgentHost/Endpoints/ChatEndpoints.cs`. Change the doubles in
  `NexusOps.Tests/Sessions/Doubles.cs` and `NexusOps.Tests/AgentHost/ChatGuardrails/ChatGuardrailTestHost.cs`.

**Checkpoint**: T002 to T004 pass, and the shared budget's tests are green.

---

## Phase 3: User Story 2 - An operator learns that the AI model fails, and why (Priority: P1)

**Goal**: log, metric and health tell of a failing model, and approvals go on.

**Independent test**: a stand-in for the Responses API that fails in each way.

### Tests (write first)

- [X] T007 [P] [US2] `NexusOps.Tests/AgentHost/ModelFailureTests.cs` (new): the real client of `AddAgentServices` and the real chat endpoint against a loopback stand-in for the Responses API,
  which `_handoff/043-plan-checks/model/` shows:
  - every row of the table in D5, and a secure address where nobody speaks TLS (`unreachable`): the kind, the status, the level, exactly one `chat.model_failed` with the token of the conversation, one count of the metric;
  - the answer to the caller is today's `500`, also for an answer marked `failed`; an answer cut short by a content filter stays a `200`;
  - silence ends as `no_answer` at the limit; a 429 that asks for a longer wait than the limit ends as `refused` with 429; both at once do not mix;
  - a caller who hangs up, a failing tool and a store that is down give no model failure;
  - a failure in the second call of a chat, after a tool; the next success logs `chat.model_recovered` once, also if it comes after the 5 minutes;
  - no captured line, with its exception text and scopes, and no tag of the new metric holds the prompt, the provider's text, the address or the key.
- [X] T008 [P] [US2] `NexusOps.Tests/AgentHost/ModelHealthTests.cs` (new), with the real `MapDefaultEndpoints` and a clock that the test moves: `200` with `healthy` and `degraded`; back after a success, and
  after 5 minutes but not one second before; unchanged by `prompt_refused`, by a cancellation and by asking; a check that throws answers `200`; the stand-in counts no call.
- [X] T009 [P] [US2] `NexusOps.Tests/AgentHost/AzureAIOptionsValidationTests.cs`: `CallTimeoutSeconds` at 5, 600, one beyond each, and text.

### Implementation

- [X] T010 [US2] Create `NexusOps.AgentHost/Model/ModelFailure.cs`, the kinds and the only place that classes an exception, and `NexusOps.AgentHost/Model/ModelCallException.cs` with kind and status and no
  text of the provider.
- [X] T011 [US2] Create `NexusOps.AgentHost/Model/ModelState.cs` with the health check that reads it, and `NexusOps.AgentHost/Model/ModelSignals.cs` with the two log events and the meter
  (contracts/settings-and-signals.md).
- [X] T012 [US2] Create `NexusOps.AgentHost/Model/ModelWatchingChatClient.cs`: the limit over all tries, the class, the state, and an answer marked `failed` as an exception, also for a streamed answer. Put it directly around the model's
  client in `NexusOps.AgentHost/Extensions/AgentServiceExtensions.cs`, together with the policy that notes the last status (D6); types of the Responses API stay in that file. Add `CallTimeoutSeconds` to
  `NexusOps.AgentHost/Configuration/AzureAIOptions.cs` and its validator.
- [X] T013 [US2] `NexusOps.AgentHost/Services/AgentService.cs` logs and counts a `ModelCallException`. `NexusOps.AgentHost/Program.cs` adds the meter, and the check with the tag `ready` and the failure status
  `Degraded`.

**Checkpoint**: T007 to T009 pass, and `ToolDataMarkingTests` and `ChatFailureResponseTests` are green.

---

## Phase 4: User Story 3 - Timeouts can be set, and wrong ones are refused (Priority: P2)

**Goal**: eight settings replace eight constants, and the relations are checked.

**Independent test**: hosts with each value changed, out of range, and not fitting.

### Tests (write first)

- [X] T014 [P] [US3] `NexusOps.Tests/AgentHost/RequestTimeoutOptionsTests.cs` and `NexusOps.Tests/WorkflowOrchestrator/StepTimeoutOptionsTests.cs` (both new): the defaults; each key at and beyond its limits, and as text;
  each of the six relations at equality (refused) and one second beyond (accepted), with both keys in the message and no value; several faults named together; the smallest valid
  values of `OrderAction` and `OrderInvestigation` still start with the default steps.
- [X] T015 [P] [US3] `NexusOps.Tests/Bus/BoundedRequestTests.cs`: the bound is also the request's timeout and the message's time to live in MassTransit. The assertions on
  `AgentHostBus.ApproveTimeout` and `RejectTimeout` move to the options' defaults.

### Implementation

- [X] T016 [US3] `NexusOps.Messaging/BoundedRequest.cs` hands its bound to `GetResponse`. Create `NexusOps.Contracts/Configuration/StepTimeoutOptions.cs` with the three values, their ranges and the longest
  investigation and execution computed from them.
- [X] T017 [US3] AgentHost: create `NexusOps.AgentHost/Messaging/RequestTimeoutOptions.cs` with the validator of its three relations. `AgentHostBus.cs` registers both and its clients without a time.
  `NexusOps.AgentHost/Tools/OrderTools.cs` and `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs` read the options.
- [X] T018 [US3] Orchestrator: `StepTimeoutOptions` is registered by both `Add…Lifecycle` methods, and checked against `OrderAction` and `OrderInvestigation` in their validators.
  `OrderActionExecutionConsumer.cs`, `OrderActionValidationConsumer.cs` and `NexusOps.WorkflowOrchestrator/OrderInvestigation/InvestigationFanOutConsumer.cs` read it. Correct the comments that name 5 seconds.
- [X] T019 [US3] Prove that each changed value is used, not only read: extend `NexusOps.Tests/WorkflowOrchestrator/OrderActionExecutionConsumerTests.cs`, `InvestigationFanOutConsumerTests.cs`,
  `NexusOps.Tests/Tools/ToolCancellationTests.cs` and `NexusOps.Tests/AgentHost/ApprovalTimeoutTests.cs` with one case for each of the eight, at 1 second.
  `OrderActionLifecycleOptionsValidationTests.cs` computes 75.85 s from the options.
- [X] T020 [P] [US3] Tests first, then code, for `--chat-timeout`: `NexusOps.Tests/Evaluation/CliOptionsTests.cs`, `NexusOps.Tests/Evaluation/LiveRunnerTests.cs`, `NexusOps.Evaluation/CliOptions.cs`,
  `NexusOps.Evaluation/LiveRunner.cs`. The text about a used-up budget also names the caller's share.
- [X] T021 [US3] Search `NexusOps.AgentHost/` and `NexusOps.WorkflowOrchestrator/` for `FromSeconds(` and `RequestTimeout.After(`: no fixed wait for another service is left, except those that spec.md leaves out.

**Checkpoint**: T014, T015 and T019 pass.

---

## Phase 5: User Story 4 - The daily count can be trusted (Priority: P2)

**Goal**: no false warning, no wait for the connection, nothing lost in an orderly stop.

**Independent test**: a store that is slow at first, down, or silent, on a host that starts.

- [X] T022 [US4] Tests first, `NexusOps.Tests/AgentHost/ChatGuardrails/TallyStartTests.cs` (new):
  - a first write of 400 ms at the start logs nothing, before and after a first chat;
  - a store that stays down logs one `tally_degraded` 5 seconds after the start, without a chat, and `tally_recovered` once later;
  - a connection that blocks for 15 seconds holds up neither the host's start nor a chat, for the count and for the sessions; the limits of FR-019 hold;
  - a connection that fails is tried again at the next use.
- [X] T023 [US4] Create `NexusOps.AgentHost/Services/RedisConnection.cs`. `NexusOps.AgentHost/Guardrails/RedisTokenTallyStore.cs` and `NexusOps.AgentHost/Services/RedisSessionListStore.cs` await it.
- [X] T024 [US4] Create `NexusOps.AgentHost/Guardrails/TallyWarmUp.cs`, register it in `ChatGuardrailServiceExtensions.cs`, and keep `DailyTokenBudget.cs` quiet until it has ended (D4).
- [X] T025 [P] [US4] `NexusOps.IntegrationTests/WorkflowOrchestratorFixture.cs` keeps the arguments of `redis` before it removes the resource. `NexusOps.IntegrationTests/RedisSettingsTests.cs` (new) asserts `--save 1 1`
  and no append-only file.
- [X] T026 [US4] `NexusOps.AppHost/AppHost.cs`: `.WithPersistence(TimeSpan.FromSeconds(1), 1)`, with the two warnings of D3 as a comment.

**Checkpoint**: T022 passes, and the session tests are green.

---

## Phase 6: User Story 5 - Changing the identity provider is safe (Priority: P3)

**Goal**: nobody approves a request from another provider.

**Independent test**: one person under two issuers, over the real saga.

- [X] T027 [P] [US5] Tests first: `NexusOps.Tests/WorkflowOrchestrator/OrderActionSagaTests.cs` (refused, unchanged, still pending, can be rejected and then answers as today; the same subject under another issuer; another
  subject under another issuer; an overdue action expires first), and `PendingOrderActionsConsumerTests.cs` (`other_provider`; no issuer in the list). Two present tests state the old rule and are
  reversed on purpose: `TheIdentityRule_IgnoresDisplayName_ButNotIssuer` and `TheSameSubjectFromAnotherIssuer_CanApprove`.
- [X] T028 [P] [US5] Tests first: `NexusOps.Tests/AgentHost/ApprovalEndpointTests.cs` (the `409` word for word, and the log line with the token only) and
  `NexusOps.Tests/Contracts/OrderActionContractCompatibilityTests.cs` (the number 7; the other numbers stay).
- [X] T029 [US5] `NexusOps.Contracts/Dtos/OrderAction.cs` and `PendingOrderAction.cs`: the two values. `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionApprovalRule.cs` in the order of
  contracts/approval-and-upgrade.md, and the reply in `OrderActionSaga.cs`.
- [X] T030 [US5] `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs`: the refusal, and the descriptions of the approval and the list.

**Checkpoint**: T027 and T028 pass.

---

## Phase 7: Integration

- [X] T031 `NexusOps.IntegrationTests/ApprovalLifecycleTests.cs`: a request by one person under issuer A, then approve and list under issuer B, then reject, over the real broker and database. The order stays unchanged.
- [X] T032 The offline suite in Release without new warnings, `npm test` in `notification-service/`, and `--validate-only`. `git diff` on the unchanged paths of the standing rules is empty.
- [X] T033 The integration suite once, alone: 41 and the new cases.
- [X] T034 Undo each rule of quickstart.md section 2 in a temporary copy, one at a time, and note the test that fails. A rule that no test notices gets a test. For `prompt_refused`, undo
  each of the two codes.

---

## Phase 8: Live check (no Azure tokens, no token of the maintainer)

- [X] T035 Write the drill in `_handoff/043-drill/`, reusing `_handoff/041-drill/`: the stand-in for the model, the script that makes signing keys and callers for two issuers without printing them, and the ten steps of
  quickstart.md section 3. Each step prints one line with the wanted and the seen result. The AppHost runs from a new worktree at `0817813`, with every Azure and issuer setting from the
  environment.
- [X] T036 `README.md`, first version (FR-023, FR-027): the settings with default, range and relations; the share; what each kind of model failure means and what to do; the procedure "Changing the
  identity provider"; Redis in production; what an upgrade changes, **before** the steps.
- [X] T037 **Before:** steps 1, 2 and 5 to 9 on the old code. Leave one action of issuer A waiting.
- [X] T038 **After:** put this branch's code into the same worktree, and run steps 1 to 10 on the same volumes. In step 8, follow README.md word for word. Then remove the drill's volumes, containers and worktree, and
  no others.

---

## Phase 9: Docs and close-out

- [X] T039 [P] `CLAUDE.md`: an entry in Current Build State, the settings, the health paragraph of AgentHost, the description and count of the tests; correct `README.md` after T038.
- [X] T040 [P] `specs/043-limits-and-operations/summary.md`: before and after for each step, the undone rules, the results of the suites, and what is not covered. And a draft of the register's text in
  `_handoff/043-register-followup.md`: SEC-7, REL-6, QUA-3, QUA-8 and SEC-10 fixed.
- [X] T041 Final check: the commands of all CI jobs that a pull request runs, `git diff --check`, `/speckit-analyze` on the finished feature, and `/speckit-checklist`. Then report to the maintainer, who
  triggers the commit.

---

## Requirements to tasks

| Requirements | Tasks |
|---|---|
| FR-001, FR-003, FR-004, FR-008 | T003 to T006, T038 |
| FR-002, FR-025 | T002, T006 |
| FR-005 to FR-007, FR-021 | T003, T005 |
| FR-009 to FR-011, FR-014, FR-028 | T007, T009, T010, T012, T013 |
| FR-012, FR-013 | T008, T011, T013 |
| FR-015 to FR-017 | T014 to T019, T021 |
| FR-018 | T020 |
| FR-019 | T022 to T024 |
| FR-020 | T025, T026, T038 |
| FR-022 | T027 to T031 |
| FR-023, FR-027 | T036, T039 |
| FR-024 | T002, T014, T038 |
| FR-026 | T037, T038 |
| SC-001 to SC-009 | T038 |
| SC-004 | T007, T038 |
| SC-005 | T014, T038 |

---

## Dependencies & Execution Order

- **US1** first: US2 and US4 change files that it changes (`AgentService.cs`, `DailyTokenBudget.cs`).
- **US2, US3, US4 and US5** do not need each other. US3 and US5 both change `ApprovalEndpoints.cs`, so they run one after the other.
- **Phase 7** needs all stories. **Phase 8** needs Phase 7. T037 needs only T035, so it can run earlier.
- **Phase 9:** T039 and T040 after T038. T041 is last.

One session does the tasks in order. No worker lanes are planned.

## Parallel Example

```text
T001 → US1: T002, T003, T004 [P] → T005 → T006
     → US2: T007, T008, T009 [P] → T010 → T011 → T012 → T013
     → US3: T014, T015 [P] → T016 → T017 → T018 → T019 → T021        (T020 at any time)
     → US4: T022 → T023 → T024 → T026                                (T025 at any time)
     → US5: T027, T028 [P] → T029 → T030
all  → T031 → T032, T033 → T034 → T035 → T036 → T037 → T038 → T039, T040 [P] → T041
```

## Implementation Strategy

**MVP first.** US1 alone closes SEC-7 and can be released by itself. **US2** is the most useful next one, because it shows a failing model for the first time.

**The risk is in US2.** It sits in the path of every chat, and a mistake there could log a prompt or end good calls. So every kind of failure is tested with the real client (T007), every captured line is
searched, and the live check repeats it with the running system. **US4** changes how Redis is used at the start, so the session tests must stay green.
