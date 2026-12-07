# Implementation Plan: Fail-Fast Azure AI Configuration and Honest Approval Timeout

**Branch**: `013-azureai-validation-approve-timeout` | **Date**: 2026-12-07 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/013-azureai-validation-approve-timeout/spec.md`

## Summary

Two small, independent corrections in `NexusOps.AgentHost`, plus the setup text that depends on them:

1. **Startup validation (#111, #123, #115).** Add an `IValidateOptions<AzureAIOptions>` validator (new `AzureAIOptionsValidator`) and wire it with `AddOptions<AzureAIOptions>()…ValidateOnStart()` in `AddAgentServices`. It reports *every* invalid key in one failure (Endpoint / DeploymentName / ApiKey; missing, whitespace, or `<…>` placeholder; Endpoint must be an absolute http(s) URI) and never prints the API key. The `AZURE_AI_FOUNDRY_API_KEY` fallback stays in the options configure step, which runs before validation, and now treats any `<…>` placeholder (not just the literal `<your-api-key>`) as absent. The three guards inside the `AzureOpenAIClient` factory are deleted — validation has one source of truth. No new fallback names (#115).
2. **`/approve` 504 (#109).** Replace the false "was recorded" wording with the `/reject`-parallel "could not be confirmed… safe to retry — a decision is only ever applied once" and fix the code comment (the request can expire unread, leaving the saga `AwaitingApproval`). The wording makes no promise about what a retry returns: it answers `AlreadyDecided`, carrying `ExecutionOutcome` only once execution has finished (`OrderActionSaga.AlreadyDecidedResult`), none while `Executing`.
3. **Setup entry points (#117).** CLAUDE.md (Running / Configuration / CI-credentials sections), `NexusOps.Evaluation/ConsoleReport.cs` SKIPPED banner, README §2 each prescribe all three settings (+ `AzureAI__*` forms, fail-fast).

No saga, contract, AppHost, or message change. Side effect (intended): `dotnet run --project NexusOps.AppHost` without Azure AI settings now shows `agent-host` failing at startup with a clear message instead of running Healthy and 500-ing every chat.

## Technical Context

**Language/Version**: C# / .NET 10; Markdown.

**Primary Dependencies**: Existing only — `Microsoft.Extensions.Options` (`IValidateOptions<T>`, `ValidateOnStart`), MassTransit 8.5.11 (test harness already referenced by `NexusOps.Tests`). No new packages.

**Storage**: N/A.

**Testing**: xUnit in `NexusOps.Tests`, offline and credential-free (see [research.md](research.md) D5–D6): validator unit tests mirroring `SessionConfigurationTests`; a host-start test proving `ValidateOnStart` is wired through `AddAgentServices`; endpoint tests for both 504 responses using the MassTransit in-memory harness with a short request timeout and no consumer (a genuine `RequestTimeoutException`).

**Target Platform**: Linux dev/CI (GitHub runners, `Production` env, no Azure secrets; CI never starts the AgentHost).

**Project Type**: Multi-project .NET solution (existing).

**Performance Goals**: N/A.

**Constraints**: No behaviour change for valid configs; no new fallback env names; messages never echo the key; do not edit `ISSUES.md`, constitution, existing `specs/00x-*`, or the three "already claims ValidateOnStart" lines (verify only).

**Scale/Scope**: ~1 new class, ~3 edited .cs files, ~3 new test files, 4 doc/text surfaces.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-checked after Phase 1 design — unchanged.*

- [x] **I. Cognition/Durability boundary** — Change is confined to AgentHost configuration validation and an HTTP error message; no saga/coordination logic moves.
- [x] **II. Curated tool boundaries** — No tools added or changed.
- [x] **III. Approval-gated side effects** — No mutation added; the approval path's semantics are untouched, only its 504 text. (Tension 4 of CLAUDE.md is unrelated and left open.)
- [x] **IV. Message-driven service integration** — No saga-to-service communication touched.
- [x] **V. Domain pluggability** — Validator concerns generic Azure AI model settings, not e-commerce domain. Core stays domain-agnostic.
- [x] **VI. Observability first** — No new service; `/health` and `AddServiceDefaults()` unchanged. (Fail-fast makes `/health` truthful: a misconfigured host no longer reports Healthy.)

No violations; Complexity Tracking not needed.

## Project Structure

### Documentation (this feature)

```text
specs/013-azureai-validation-approve-timeout/
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/
│   ├── azureai-settings.md
│   └── approval-timeout-responses.md
├── checklists/requirements.md
└── tasks.md            # /speckit-tasks
```

### Source Code (repository root)

```text
NexusOps.AgentHost/
├── Configuration/
│   ├── AzureAIOptions.cs              # unchanged
│   └── AzureAIOptionsValidator.cs     # NEW — IValidateOptions<AzureAIOptions>
├── Extensions/AgentServiceExtensions.cs   # wire ValidateOnStart; drop factory guards; placeholder-aware key fallback
└── Endpoints/ApprovalEndpoints.cs         # /approve 504 wording + comment
NexusOps.Evaluation/ConsoleReport.cs       # SKIPPED banner: all three settings
NexusOps.Tests/
├── AgentHost/AzureAITestHost.cs                 # NEW — hermetic host builder (in-memory config only; never env/user-secrets)
├── AgentHost/AzureAIOptionsValidationTests.cs   # NEW — validator rules, multi-error, fallback
├── AgentHost/AgentServicesStartupTests.cs       # NEW — host built with AddAgentServices refuses to start
└── AgentHost/ApprovalTimeoutTests.cs            # NEW — approve + reject 504 pinned
CLAUDE.md                                  # 3 sections + Active Feature Plan line + Build State bullet
README.md                                  # §2 setup
```

**Structure Decision**: Existing layout; tests grouped under a new `NexusOps.Tests/AgentHost/` folder (the project groups by area: Sessions, Tools, …).

## Complexity Tracking

None.
