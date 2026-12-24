# Quickstart: Limits and Operations

## 1. Setup

- Nothing has to be configured. There is no new package, project, message or migration.
- **Offline:** `dotnet test NexusOps.deployable.slnf` (baseline at `0817813`: 1397 of 1397).
- **Integration suite:** `dotnet test NexusOps.IntegrationTests --blame-hang-timeout 10m` (baseline 41 of 41). Nothing else may run beside it.
- Restore `frontend/package-lock.json` after every AppHost or integration run.

## 2. Test map

| Requirement | Test | Asserts |
|---|---|---|
| FR-001 to FR-006, FR-021 | `AgentHost/ChatGuardrails/CallerShareTests` (new) | the share for one and two callers, two instances and a restart; failed and cancelled chats; an outage; a store that lost its data; a new day |
| FR-001, FR-003, FR-008 | `AgentHost/ChatGuardrails/DailyBudgetEndpointTests` (changed) | both refusals word for word; no model call; approvals and the end of a conversation still work |
| FR-002, FR-016 | `AgentHost/ChatGuardrails/ChatGuardrailOptionsValidationTests` (changed) | the default follows the budget; a share above it is refused |
| FR-025 | the same file | the default share is above the 368,946 tokens of the recorded full evaluation, which is not run again |
| FR-007 | `CallerShareTests` | the keys and fields of the store, the log and the metrics hold no name, issuer or subject |
| FR-004, FR-005 | `AgentHost/ChatGuardrails/DailyTokenBudgetTests` (changed only for the caller argument) | the shared budget is as before |
| FR-019 | `AgentHost/ChatGuardrails/TallyStartTests` (new) | no warning with a slow first write; one with a store that stays down; the start and the first chat do not wait for the connection |
| FR-009 to FR-011, FR-013, FR-014, FR-028 | `AgentHost/ModelFailureTests` (new) | every row of the table in research D5 through the real client and a stand-in: kind, status, one log line, one count, the answer; no text of the prompt or provider in any line |
| FR-012, FR-013 | `AgentHost/ModelHealthTests` (new) | 200 and `degraded`; healthy after a success and after 5 minutes; no call to the model; a check that throws does not take the service out of use |
| FR-015 to FR-017 | `AgentHost/RequestTimeoutOptionsTests`, `WorkflowOrchestrator/StepTimeoutOptionsTests` (new) | defaults; each key at and beyond its limits; each relation at the limit and one second beyond; both keys named; a changed value is really used |
| FR-018 | `Evaluation/CliOptionsTests`, `LiveRunnerTests` (changed) | the option and its use |
| FR-020 | `NexusOps.IntegrationTests/RedisSettingsTests` (new) | the AppHost asks Redis for a snapshot every second |
| FR-022 | `WorkflowOrchestrator/OrderActionSagaTests`, `PendingOrderActionsConsumerTests`, `AgentHost/ApprovalEndpointTests`, `Contracts/OrderActionContractCompatibilityTests` (changed) | the refusal, its order, the list, the 409, the number 7 |
| FR-022 with real services | `NexusOps.IntegrationTests/ApprovalLifecycleTests` (changed) | refused under another provider, still pending, then rejected |

Each rule is undone once, and at least one test must fail: the share, its default, the caller's own refusal, the republished counts, the quiet start, each
kind of failure, the repeats' last status, `prompt_refused` leaving the health alone, the 5 minutes, the cap at `degraded`, each relation, and the
refusal across providers.

## 3. Live check (FR-026; no Azure tokens, no token of the maintainer)

The real AppHost in a separate worktree with its own volumes, first at `0817813`, then with this branch on the same volumes. `AzureAI__Endpoint`
points to a stand-in for the model on this computer that answers, calls a tool, or fails, as the prompt says. The drill makes its own signing key and
callers for each of two issuers and passes them as environment variables, so it reads no user secret.

| Step | Before | After |
|---|---|---|
| **1** alice chats until refused (small limits), then bob chats | bob is refused too | bob is answered; alice is still refused after a restart; alice can still approve (SC-001) |
| **2** the model refuses, is stopped, stays silent, breaks off, answers "failed" | no log, healthy; the silent one holds the chat for minutes; "failed" is an empty answer | log, metric, `degraded` with 200; approvals work; healthy after a success (SC-002, SC-003) |
| **3** search all logs for the prompt, the provider's text, the keys, the names | – | nothing (SC-004) |
| **4** a step slower than 5 seconds, with longer settings given once to the AppHost; then values that do not fit | – | the approval is answered; the start is refused, naming both (SC-005) |
| **5** tokens used, orderly stop, start; 3 times. Then the counts are deleted in Redis while AgentHost runs, and a chat is sent | the count is lower | the same count each time (SC-007); both counts are back (FR-021), and every key expires within 2 days (FR-007) |
| **6** ten starts with a first chat | noted for 3 starts | no warning (SC-006) |
| **7** AgentHost's program started by itself, with the drill's settings and an address where no Redis listens (the AppHost would wait for Redis) | the first chat waits 5 to 15 seconds | at most 1.5 seconds of waiting for the store before the model call and 3 in total, beyond what a first chat takes with Redis, and one warning |
| **8** a request under issuer A, approved under issuer B by the same person | executed | refused, listed as `other_provider`, rejected; then the procedure from README.md (SC-008) |
| **9** the time from the request to the first model call, 50 chats | noted | less than 50 ms more (SC-009) |
| **10** the old version again | – | starts and goes on with the count (FR-024) |

The drill prints no password, key or token.
