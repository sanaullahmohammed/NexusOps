# Research: 013 Azure AI validation & approve-timeout wording

## D1 — Validation mechanism
**Decision**: `IValidateOptions<AzureAIOptions>` implemented by `AzureAIOptionsValidator`, registered as a singleton, with `AddOptions<AzureAIOptions>().Configure(...).ValidateOnStart()`.
**Rationale**: DataAnnotations can express required/URL but not "placeholder `<…>` = missing", and its per-property messages are less controllable; a validator collects *all* failures into one `ValidateOptionsResult.Fail(IEnumerable<string>)`, and `OptionsValidationException` then lists every key. `ValidateOnStart` makes the generic host fail in `StartAsync`, before Kestrel accepts requests.
**Alternatives**: DataAnnotations + custom attribute (more ceremony, same result; the session options precedent uses it only because its rules are numeric ranges). Manual throw in `Program.cs` (bypasses the options pipeline, untestable without a host).

## D2 — Placeholder rule
**Decision**: a value is *missing* if null/whitespace, or after `Trim()` starts with `<` and ends with `>`.
**Rationale**: matches the tracked `<your-endpoint>`/`<your-deployment>`/`<your-api-key>` forms without rejecting legitimate values that merely contain angle brackets mid-string.

## D3 — API-key fallback
**Decision**: keep `AZURE_AI_FOUNDRY_API_KEY` in the configure step (runs before validators); trigger it when ApiKey is missing **per D2** (today only the literal `<your-api-key>` triggers it). A placeholder fallback value is itself rejected by the validator.
**Rationale**: preserves CI/container behaviour (CLAUDE.md Configuration), single rule for "missing".
**Alternative**: `PostConfigure` — equivalent ordering; not needed.

## D4 — Endpoint / DeploymentName env names (#115)
**Decision**: no new fallbacks. `AzureAI__Endpoint`, `AzureAI__DeploymentName`, `AzureAI__ApiKey` bind through standard configuration already.
**Rationale**: a second naming scheme would be redundant; docs just need to prescribe the existing forms.

## D5 — Proving `ValidateOnStart` is wired
**Decision**: test builds `Host.CreateApplicationBuilder()` with in-memory config, calls `AddAgentServices(config)`, and asserts `host.StartAsync()` throws `OptionsValidationException` naming the keys (and a valid config starts). Nothing in `AddAgentServices` resolves the Azure client at start, so no network/credentials.
**Rationale**: options-only unit tests (as in `SessionConfigurationTests`, which call `.Value`) would pass even without `ValidateOnStart`; only a started host proves the wiring.

## D6 — Testing the 504 responses offline
**Decision**: `WebApplication` on loopback (port 0) mapping `MapApprovalEndpoints()`, with MassTransit's in-memory test harness and `AddRequestClient<ApproveOrderAction>(RequestTimeout.After(ms: …))` / same for reject, **no consumer** registered → a real `RequestTimeoutException` at the real call site; assert status 504, ProblemDetails title/detail. Fallback if hosting is awkward: hand-rolled `IRequestClient<T>` that throws.
**Rationale**: exercises the actual endpoint code and catch blocks, no broker, no secrets.

## D7 — 504 wording facts
**Decision**: approve detail ≈ "The approval for reference {id} could not be confirmed within the timeout. It is safe to retry — a decision is only ever applied once." Title "Timed out waiting for the workflow orchestrator." Does **not** say "recorded", and does not say a retry returns the outcome. Verified against `OrderActionSaga.cs` (Approve handled only `During(AwaitingApproval)`; later states → `AlreadyDecided`; `AlreadyDecidedResult.ExecutionOutcome` null while `Executing`) and MassTransit's default TTL = request timeout (so an unread request can expire, leaving `AwaitingApproval`).
**Rationale**: true in both timeout cases (never delivered; delivered but slow to finish). It may add "check the order directly for its current state" since that remains accurate.

## D8 — Pre-existing claims
`CLAUDE.md:68`, `ROADMAP.md:67`, `WorkflowOrchestratorFixture.cs:21` ("agent-host fails its own `ValidateOnStart()`") become true with this feature; verified live at implementation (Production env, AzureAI absent) and not edited.
