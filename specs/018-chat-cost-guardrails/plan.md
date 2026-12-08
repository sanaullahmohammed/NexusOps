# Implementation Plan: Cost Guardrails for the Chat Endpoint

**Branch**: `018-chat-cost-guardrails` | **Date**: 2026-12-08 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/018-chat-cost-guardrails/spec.md`

## Summary

Close ISSUES.md SEC-3 by putting four guardrails in front of AgentHost's billed `POST /api/chat`, in this order. None of them touches the approval endpoints or `/health`.

1. **Per-caller allowance.** An ASP.NET Core fixed-window rate-limiter policy on the chat route group, partitioned by caller address. 429 ProblemDetails with `Retry-After` ([research.md](research.md) D1).
2. **Concurrency ceiling.** A singleton `ConcurrencyLimiter` with no queue, checked in a `ChatGuardrailFilter`. 429 with `Retry-After: 1` (D2).
3. **Daily token budget.** Checked in the same filter against `DailyTokenBudget`'s in-memory view, which is backed by an atomic, idempotent per-instance Redis tally per UTC day (research D4, revised during live verification) through the `IConnectionMultiplexer` Aspire already registers. Usage is recorded by `AgentService` after each model call: provider-reported tokens when present, an estimate otherwise, and failed or cancelled calls are charged an input estimate. While Redis is unreachable, each instance counts locally from its last-known total and flushes the difference on recovery. 429 with `Retry-After` until 00:00 UTC (D4, D5).
4. **Prompt length.** Checked in the handler right after the existing empty check. 400 validation problem (D3).

Caller identity honours `X-Forwarded-For` only from configured `TrustedProxies`. ASP.NET's default loopback trust is cleared (D6). All limits live in a new `ChatGuardrails` section, validated at startup (D7). The code goes in a new domain-agnostic `NexusOps.AgentHost/Guardrails/` folder (D8), with a meter, counters, a gauge, and caller-token logs (D9). Everything is testable offline (D10).

## Technical Context

**Language/Version**: C# / .NET 10; Markdown.

**Primary Dependencies**:
- Shared framework only: `Microsoft.AspNetCore.RateLimiting`, `System.Threading.RateLimiting`, `Microsoft.AspNetCore.HttpOverrides`, `System.Diagnostics.Metrics`.
- Already referenced: StackExchange.Redis 2.13.17 (through `Aspire.StackExchange.Redis.DistributedCaching` 13.6.5), `Microsoft.Agents.AI` 1.28.0, OpenTelemetry (through ServiceDefaults).
- **No new packages.**

**Storage**: Redis (existing resource), one hash per UTC day, `nexusops:chat-tokens:{yyyy-MM-dd}`, with one field per AgentHost process holding its cumulative tokens, written by a Lua max-set, and a 2-day expiry (research D4, as revised in live verification).

**Testing**: xUnit in `NexusOps.Tests` (D10).
- Loopback `WebApplication` hosts with fake `IAgentService` and `ITokenTallyStore`.
- A `ManualTimeProvider` clock.
- A real `ChatClientAgent` over a fake `IChatClient` for usage aggregation.
- No Redis, broker or credentials.

**Target Platform**: Linux containers and dev hosts; GitHub runners for CI.

**Project Type**: Multi-project .NET solution (existing); this changes `NexusOps.AgentHost` only.

**Performance Goals**:
- No Redis round trip on the request's admission path. The budget check reads memory, except for one bounded publish of at most 250 ms when the view is more than 10 s old. The publish is an idempotent write that doubles as the read and carries any outage backlog.
- A recording write of at most 250 ms after the model call.
- A concurrency refusal is answered in under 1 s (SC-003).

**Constraints**:
- No 5xx from any guardrail when Redis is down (FR-014).
- Requests within all limits behave unchanged (FR-015).
- Logs never contain the prompt or the raw caller address (FR-011).
- No change to sagas, contracts, AppHost or ServiceDefaults.

**Scale/Scope**:
- About 9 new source files under `Guardrails/`, and 3 edited (`Program.cs`, `ChatEndpoints.cs`, `AgentService.cs`).
- About 7 new test files, and 2 test files adjusted for the new `AgentService` dependency.
- 3 documentation surfaces (README, CLAUDE.md, `appsettings.json` defaults left implicit).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-checked after Phase 1 design — unchanged.*

- [x] **I. Cognition/Durability boundary.** The guardrails are HTTP admission control and usage accounting in AgentHost. No saga, retry or compensation logic is added, and the WorkflowOrchestrator is untouched.
- [x] **II. Curated tool boundaries.** No tools are added or changed. The guardrails sit in front of the agent, not inside its tool set.
- [x] **III. Approval-gated side effects.** No mutation is added. The approval endpoints are explicitly excluded from every guardrail (FR-013), so the human gate's semantics are unchanged.
- [x] **IV. Message-driven service integration.** No saga-to-service communication is touched. The tally talks to Redis, which AgentHost already uses, not to a domain service.
- [x] **V. Domain pluggability.** `Guardrails/` is domain-agnostic: it limits a generic chat endpoint and counts model tokens, with no e-commerce types. (CLAUDE.md's open tension 5 about Principle V is unrelated and stays open.)
- [x] **VI. Observability first.** There is no new service. The existing AgentHost gains a meter registered with OpenTelemetry (D9) and structured rejection and tally-state logs. Health checks are unchanged: the guardrails never affect `/health`.

No violations, so Complexity Tracking is not needed.

## Project Structure

### Documentation (this feature)

```text
specs/018-chat-cost-guardrails/
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/
│   ├── chat-guardrail-responses.md
│   └── chat-guardrail-settings.md
├── checklists/requirements.md
└── tasks.md            # /speckit-tasks
```

### Source Code (repository root)

```text
NexusOps.AgentHost/
├── Guardrails/                              # NEW — domain-agnostic chat cost guardrails
│   ├── ChatGuardrailOptions.cs              # settings + defaults (D7)
│   ├── ChatGuardrailOptionsValidator.cs     # IValidateOptions, every bad key named (D7)
│   ├── ChatGuardrailServiceExtensions.cs    # AddChatGuardrails / UseChatGuardrails / WithChatGuardrails (D1, D6)
│   ├── ChatGuardrailFilter.cs               # concurrency + daily budget (D2)
│   ├── IDailyTokenBudget.cs                 # check + record surface used by filter and AgentService
│   ├── DailyTokenBudget.cs                  # local view, rollover, degraded/recovered (D4)
│   ├── ITokenTallyStore.cs                  # PublishAsync: idempotent per-instance cumulative count per UTC day
│   ├── RedisTokenTallyStore.cs              # Lua max-set on a per-day hash via IConnectionMultiplexer (D4)
│   ├── ChatGuardrailMetrics.cs              # meter, counters, gauge (D9)
│   └── CallerLogToken.cs                    # non-reversible caller token (D9)
├── Endpoints/ChatEndpoints.cs               # prompt-length check (D3); WithChatGuardrails(); ProducesProblem(429)
├── Services/AgentService.cs                 # charge usage after RunAsync / on failure (D5)
└── Program.cs                               # AddChatGuardrails, UseChatGuardrails, meter registration
NexusOps.Tests/
├── AgentHost/ChatGuardrails/
│   ├── ChatGuardrailTestHost.cs             # NEW — loopback host + fakes wiring
│   ├── ChatGuardrailOptionsValidationTests.cs
│   ├── PromptLengthTests.cs
│   ├── PerCallerRateLimitTests.cs           # incl. trusted vs untrusted X-Forwarded-For
│   ├── ConcurrencyGuardrailTests.cs
│   ├── DailyTokenBudgetTests.cs             # unit: rollover, outage, recovery, staleness refresh
│   ├── DailyBudgetEndpointTests.cs          # 429 + Retry-After to midnight
│   └── UsageAccountingTests.cs              # charge rules + real ChatClientAgent aggregation check
├── ManualTimeProvider.cs                    # NEW — advanceable clock
└── Sessions/AgentServiceTests.cs, AgentServiceToolsInvokedTests.cs, Doubles.cs  # no-op budget double
README.md, CLAUDE.md                         # Configuration + guardrail docs (FR-018)
```

**Structure Decision**: an existing multi-project solution. All production changes are confined to `NexusOps.AgentHost`, and tests to `NexusOps.Tests`. No project, package, AppHost or CI change.

## Post-merge follow-up (not in this branch)

Flip ISSUES.md SEC-3 to `fixed-in-#NN` once the PR number is known, the same way #153 did for SEC-5 and REL-9 (FR-018).
