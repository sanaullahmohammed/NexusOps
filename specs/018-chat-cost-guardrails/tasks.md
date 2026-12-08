---
description: "Task list for feature 018 — cost guardrails for the chat endpoint"
---

# Tasks: Cost Guardrails for the Chat Endpoint

**Input**: Design documents from `/specs/018-chat-cost-guardrails/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. FR-017 and SC-008 demand automated, credential-free tests for every guardrail. Within each story, tests are written first and must fail before the implementation lands.

**Organization**: Grouped by user story (spec.md). The D-numbers refer to [research.md](research.md).

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: US1–US4 from spec.md

---

## Phase 1: Setup

- [X] T001 Create the folders `NexusOps.AgentHost/Guardrails/` and `NexusOps.Tests/AgentHost/ChatGuardrails/`. Confirm that no package or `.csproj` change is needed: rate limiting, forwarded headers and metrics are in the shared framework, and `IConnectionMultiplexer` comes from the existing `Aspire.StackExchange.Redis.DistributedCaching` (plan, Technical Context).

---

## Phase 2: Foundational (blocks every story)

- [X] T002 [P] Create `NexusOps.AgentHost/Guardrails/ChatGuardrailOptions.cs`: `SectionName = "ChatGuardrails"`, with properties `MaxPromptLength` (4000), `PerCallerPermitLimit` (10), `PerCallerWindowSeconds` (60), `MaxConcurrentRequests` (10), `DailyTokenLimit` (long, 1_000_000) and `TrustedProxies` (`string[]`, empty), each with an XML doc giving its default and meaning (data-model.md).
- [X] T003 [P] Create `NexusOps.AgentHost/Guardrails/ChatGuardrailMetrics.cs`:
  - `MeterName = "NexusOps.AgentHost.ChatGuardrails"`;
  - guardrail tag constants `prompt_length`, `per_caller`, `concurrency`, `daily_budget`;
  - counter `nexusops.chat.guardrail.rejections`, with `RecordRejection(string guardrail)`;
  - counter `nexusops.chat.tokens`, with `RecordTokens(long)`;
  - `ObserveTokensToday(Func<long>)`, which registers the observable gauge `nexusops.chat.tokens.today`.

  It is a singleton built from `IMeterFactory` (D9).
- [X] T004 [P] Create `NexusOps.AgentHost/Guardrails/CallerLogToken.cs`: `For(IPAddress?)` returns the first 8 hex characters of the SHA-256 of the address string, or `"unknown"` for null. Use the same derivation as `Services/SessionLogToken.cs`, with an XML doc explaining why the two types are separate (D9).
- [X] T005 Create `NexusOps.AgentHost/Guardrails/ChatGuardrailServiceExtensions.cs` with:
  - `AddChatGuardrails(this IServiceCollection, IConfiguration)`: `AddOptions<ChatGuardrailOptions>().Bind(section).ValidateOnStart()`, plus the `ChatGuardrailMetrics` singleton;
  - `UseChatGuardrails(this WebApplication)`: empty for now;
  - `WithChatGuardrails(this RouteGroupBuilder)`: returns the group unchanged for now.

  Then wire `NexusOps.AgentHost/Program.cs`:
  - `builder.Services.AddChatGuardrails(builder.Configuration)`;
  - `builder.Services.AddOpenTelemetry().WithMetrics(m => m.AddMeter(ChatGuardrailMetrics.MeterName))`;
  - `app.UseChatGuardrails()` immediately after `app.UseExceptionHandler()` and before the `Map*` calls.
- [X] T006 [P] Create `NexusOps.Tests/ManualTimeProvider.cs`: a `TimeProvider` with a settable `UtcNow` and `Advance(TimeSpan)`. Its XML doc says why `FixedTimeProvider` is not enough here: midnight reset and `Retry-After` need a clock that moves.
- [X] T007 Create `NexusOps.Tests/AgentHost/ChatGuardrails/ChatGuardrailTestHost.cs`. It builds a loopback host (`WebApplication.CreateSlimBuilder`, `http://127.0.0.1:0`, the `ApprovalTimeoutTests` pattern) from:
  - an in-memory `ChatGuardrails:*` config dictionary;
  - a `FakeChatAgentService : IAgentService` that counts calls, can block on a `TaskCompletionSource`, and returns a fixed `ChatResponse`;
  - a `FakeTokenTallyStore`;
  - a `ManualTimeProvider`.

  The host calls `AddChatGuardrails` and `UseChatGuardrails`, `MapChatEndpoints`, and an unguarded `GET /ping`. It exposes `HttpClient PostChatAsync(prompt, forwardedFor?)` and the fakes.

**Checkpoint:** the solution builds with the guardrails wired but inert, and `dotnet test NexusOps.deployable.slnf` is still 200/200.

---

## Phase 3: User Story 1 — Oversized prompts are refused before they cost anything (P1) 🎯 MVP

**Goal**: a prompt over `MaxPromptLength` gets a 400 before any session or model work (FR-001, FR-002).

**Independent test**: `PromptLengthTests` against the test host with `MaxPromptLength = 10`.

### Tests (write first, expect failure)

- [X] T008 [P] [US1] Create `NexusOps.Tests/AgentHost/ChatGuardrails/PromptLengthTests.cs`:
  - a 10-character prompt reaches the fake agent;
  - an 11-character prompt returns 400 with `errors.prompt` containing `"at most 10 characters"`, and the fake agent's call count is 0;
  - a whitespace-only prompt longer than 10 characters still returns the existing `"A prompt is required…"` message;
  - an oversized prompt sent with a `sessionId` never reaches the agent, so no session is resolved.

### Implementation

- [X] T009 [US1] Edit `NexusOps.AgentHost/Endpoints/ChatEndpoints.cs`:
  - inject `IOptions<ChatGuardrailOptions>` and `ChatGuardrailMetrics` into the handler;
  - after the existing empty check, reject `request.Prompt.Length > MaxPromptLength` with `Results.ValidationProblem` on `prompt`, worded as in contracts/chat-guardrail-responses.md row 4;
  - record a `prompt_length` rejection metric and log `chat_guardrail.rejected` with `CallerLogToken`.

**Checkpoint:** T008 passes, and the existing chat tests still pass.

---

## Phase 4: User Story 2 — One caller cannot monopolise the paid endpoint (P1)

**Goal**: a per-caller fixed-window allowance, 429 with `Retry-After`, and caller identity that can't be spoofed (FR-003, FR-004, FR-013).

**Independent test**: `PerCallerRateLimitTests` with `PerCallerPermitLimit = 3`.

### Tests (write first, expect failure)

- [X] T010 [P] [US2] Create `NexusOps.Tests/AgentHost/ChatGuardrails/PerCallerRateLimitTests.cs`:
  - **(a)** 3 requests are served and the 4th returns 429 with `title` `"Too many chat requests."`, a `Retry-After` integer ≥ 1, and no agent call;
  - **(b)** with `TrustedProxies = ["127.0.0.1"]`, caller A (`X-Forwarded-For: 203.0.113.1`) exhausts its allowance while caller B (`203.0.113.2`) is still served;
  - **(c)** with no trusted proxies, *different* `X-Forwarded-For` values share loopback's single allowance. This pins that ASP.NET's default loopback trust is cleared (D6);
  - **(d)** `GET /ping` is never limited, showing the policy is scoped to the chat group (FR-013);
  - **(e)** after advancing past the window, the caller is served again. Use real waiting with a 1-second window if the limiter ignores `TimeProvider`; it uses its own clock.

### Implementation

- [X] T011 [US2] In `ChatGuardrailServiceExtensions.AddChatGuardrails`, add `AddRateLimiter`:
  - the named policy `"chat-per-caller"`: a fixed-window partition keyed by `RemoteIpAddress?.ToString() ?? "unknown"`, with `PermitLimit` and `Window` from options and `QueueLimit = 0`;
  - `OnRejected`: a 429 ProblemDetails (contracts row 1, through `IProblemDetailsService` or `Results.Problem`), `Retry-After` from `MetadataName.RetryAfter` rounded up with a minimum of 1, the `per_caller` metric, and the `chat_guardrail.rejected` log with `CallerLogToken`.

  The options are read from the validated `IOptions<ChatGuardrailOptions>` through the `AddRateLimiter` overload that takes a service provider, or through `IConfigureOptions<RateLimiterOptions>`.
- [X] T012 [US2] In `UseChatGuardrails`:
  - configure `ForwardedHeadersOptions`: `XForwardedFor`, `ForwardLimit = 1`, **`KnownProxies.Clear()` and `KnownIPNetworks.Clear()`**, then add each `TrustedProxies` entry as an `IPAddress` or an `IPNetwork`;
  - call `app.UseForwardedHeaders()`, then `app.UseRateLimiter()`.

  In `WithChatGuardrails`, call `group.RequireRateLimiting("chat-per-caller")` (D1, D6).
- [X] T013 [US2] In `NexusOps.AgentHost/Endpoints/ChatEndpoints.cs`:
  - apply `.WithChatGuardrails()` to the `/api/chat` group;
  - add `.ProducesProblem(StatusCodes.Status429TooManyRequests)`;
  - extend `WithDescription` with the prompt cap and the three 429 cases (FR-016).

**Checkpoint:** T008 and T010 pass. This is the MVP that closes the cheapest SEC-3 attacks.

---

## Phase 5: User Story 3 — The system's total model usage stays bounded (P2)

**Goal**: a concurrency ceiling and a shared daily token budget that fails closed and survives Redis outages (FR-005 to FR-008, FR-014).

**Independent test**: `ConcurrencyGuardrailTests`, `DailyTokenBudgetTests`, `DailyBudgetEndpointTests`, `UsageAccountingTests`.

### Tests (write first, expect failure)

- [X] T014 [P] [US3] (**As built:** the `PendingLocal`/`AddAsync`/`GetAsync` bullets below describe the original design; the tests now assert cumulative `Published` values, plus two regressions from the live drill — research D4's revision.) Create `NexusOps.Tests/AgentHost/ChatGuardrails/DailyTokenBudgetTests.cs`, unit tests over `DailyTokenBudget` with `FakeTokenTallyStore` and `ManualTimeProvider` (data-model.md state transitions):
  - not exhausted below the limit, and exhausted at the limit;
  - a successful record sets the view from the store's returned total, so it includes other instances' usage;
  - the store failing leaves `PendingLocal` accumulating while the limit is still enforced;
  - a store that hangs is abandoned within ~250 ms and treated as a failure;
  - recovery sends `PendingLocal + n` in one `AddAsync`, after which pending is 0;
  - a midnight rollover resets the view and drops yesterday's pending usage;
  - a view more than 10 s old is refreshed by `GetAsync` before the check, and a failed refresh keeps the old view;
  - `SecondsUntilReset` is rounded up with a minimum of 1.
- [X] T015 [P] [US3] Create `NexusOps.Tests/AgentHost/ChatGuardrails/ConcurrencyGuardrailTests.cs`. With `MaxConcurrentRequests = 2`:
  - two requests block in the fake agent;
  - a third returns 429 `"The agent is busy."` with `Retry-After: 1` in under 1 s;
  - after releasing one request, a new one is served;
  - a blocked request that throws still releases its permit.
- [X] T016 [P] [US3] Create `NexusOps.Tests/AgentHost/ChatGuardrails/DailyBudgetEndpointTests.cs`:
  - with the tally at `DailyTokenLimit` and the clock at 23:00:00 UTC, chat returns 429 `"Daily model budget exhausted."` with `Retry-After: 3600`, and the agent is not called;
  - after advancing the clock past midnight, chat is served;
  - with `FakeTokenTallyStore` failing, chat still returns 200 (no 5xx, FR-014).
- [X] T017 [P] [US3] Create `NexusOps.Tests/AgentHost/ChatGuardrails/UsageAccountingTests.cs`. Over `AgentService` with a recording `IDailyTokenBudget` fake, check the charge:
  - **(a)** `TotalTokenCount` when the response reports it;
  - **(b)** input plus output when only those are reported;
  - **(c)** `ceil(chars / 4)` when there is no usage, never 0;
  - **(d)** the input-side estimate when the agent throws, with the original `AgentInvocationException` behaviour unchanged.

  Then **(e)**, D5's aggregation check: a real `ChatClientAgent` over a fake `IChatClient` that answers with a `FunctionCallContent` (usage 10/5) and then a final text (usage 20/7), with a trivial `AIFunction` registered, must report `AgentResponse.Usage.TotalTokenCount == 42`. If it does not, change T022 to sum per-message or per-update usage, and record the finding in research.md D5.

### Implementation

- [X] T018 [P] [US3] (**As built, see research D4's revision:** the store became `PublishAsync(day, instance, instanceTotal)` → `TallyReading`, a Lua max-set on a per-day hash, replacing `AddAsync`/`GetAsync`/`INCRBY` after the live drill measured 2.6× over-counting.) (Done early, in Phase 2, because T007's test host needs it.) Create `NexusOps.AgentHost/Guardrails/ITokenTallyStore.cs`, with `Task<long> AddAsync(DateOnly day, long tokens, CancellationToken)` and `Task<long?> GetAsync(DateOnly day, CancellationToken)`.
- [X] T019 [US3] (**As built, see research D4's revision:** `PublishAsync` evaluates a Lua script that max-sets this instance's field in the per-day hash and returns the sum of all fields and the stored field. The `StringIncrementAsync`/`StringGetAsync` bullets below describe the original design.) Create `NexusOps.AgentHost/Guardrails/RedisTokenTallyStore.cs`:
  - built from `IConnectionMultiplexer`;
  - key `nexusops:chat-tokens:{yyyy-MM-dd}`;
  - `AddAsync` runs `StringIncrementAsync` and then `KeyExpireAsync(2 days, ExpireWhen.HasNoExpiry)`;
  - `GetAsync` runs `StringGetAsync` and parses the value;
  - no catch blocks: callers own the failure policy.
- [X] T020 [US3] Create `NexusOps.AgentHost/Guardrails/IDailyTokenBudget.cs` (`bool IsExhausted()`, `Task RefreshIfStaleAsync()`, `Task RecordAsync(long tokens)`, `long TotalToday`, `int SecondsUntilReset()`) and `NexusOps.AgentHost/Guardrails/DailyTokenBudget.cs`, implementing data-model.md's local view:
  - a lock around the view;
  - a 250 ms `WaitAsync` on every store call;
  - `RecordAsync` never throws;
  - `chat_guardrail.tally_degraded` and `chat_guardrail.tally_recovered` logged on transitions only;
  - the `nexusops.chat.tokens` counter on each record, and the gauge registered through `ObserveTokensToday(() => TotalToday)`.
- [X] T021 [US3] Create `NexusOps.AgentHost/Guardrails/ChatGuardrailFilter.cs` (`IEndpointFilter`), D2 order:
  1. `concurrencyLimiter.AttemptAcquire()`; on failure, 429 per contracts row 2 with `Retry-After: 1`, the `concurrency` metric and log;
  2. `await budget.RefreshIfStaleAsync()`, then if `IsExhausted()`, 429 per contracts row 3 with `Retry-After = SecondsUntilReset()`, the `daily_budget` metric and log;
  3. `try { return await next(ctx); } finally { lease.Dispose(); }`.
- [X] T022 [US3] Edit `NexusOps.AgentHost/Services/AgentService.cs`:
  - inject `IDailyTokenBudget`;
  - after a successful `RunAsync`, charge per D5 (`Usage.TotalTokenCount`, then input + output, then the size estimate);
  - in the failure `catch`, charge the input-side estimate before rethrowing as `AgentInvocationException`;
  - add a private static `EstimateTokens(int chars)` helper with a minimum of 1;
  - recording uses no request token, matching `PersistAsync`'s rationale.
- [X] T023 [US3] Add `NoOpDailyTokenBudget` and `RecordingDailyTokenBudget` to `NexusOps.Tests/Sessions/Doubles.cs`, and pass a no-op budget wherever `NexusOps.Tests/Sessions/AgentServiceTests.cs` and `NexusOps.Tests/Sessions/AgentServiceToolsInvokedTests.cs` construct `AgentService`.
- [X] T024 [US3] Register the pieces in `AddChatGuardrails`:
  - a `ConcurrencyLimiter` singleton (`PermitLimit = MaxConcurrentRequests`, `QueueLimit = 0`);
  - `TimeProvider.System` with `TryAddSingleton`;
  - `ITokenTallyStore` → `RedisTokenTallyStore` and `IDailyTokenBudget` → `DailyTokenBudget`, both singletons, with `TryAdd` so tests can replace them.

  Make `WithChatGuardrails` also call `group.AddEndpointFilter<ChatGuardrailFilter>()`.

**Checkpoint:** T014–T017 pass, along with all earlier tests.

---

## Phase 6: User Story 4 — Operators can tune and observe the guardrails (P3)

**Goal**: startup validation that names every bad key, a no-config default start, and rejection and usage metrics and logs without the prompt or the raw address (FR-009 to FR-012).

**Independent test**: `ChatGuardrailOptionsValidationTests` and `GuardrailObservabilityTests`.

### Tests (write first, expect failure)

- [X] T025 [P] [US4] Create `NexusOps.Tests/AgentHost/ChatGuardrails/ChatGuardrailOptionsValidationTests.cs`:
  - the defaults are valid;
  - each numeric key set to 0 and to −1 fails, naming `ChatGuardrails:<Key> must be greater than zero.`;
  - all five numeric keys invalid at once give five failures;
  - `TrustedProxies = ["10.0.0.1", "not-an-ip", "10.0.0.0/8", "300.1.1.1/8"]` fails naming indexes 1 and 3 only;
  - a host built with `AddChatGuardrails` and an invalid value throws `OptionsValidationException` on `StartAsync`, the 013 `AgentServicesStartupTests` pattern.
- [X] T026 [P] [US4] Create `NexusOps.Tests/AgentHost/ChatGuardrails/GuardrailObservabilityTests.cs`. Using a `MeterListener` on `ChatGuardrails.MeterName`:
  - tripping each of the four guardrails increments `nexusops.chat.guardrail.rejections` with the matching `guardrail` tag;
  - a served chat increments `nexusops.chat.tokens`;
  - `nexusops.chat.tokens.today` reports the view's total.

  With a capturing `ILoggerProvider`, check that no log message or state contains the prompt text or `"203.0.113.1"`, and that `chat_guardrail.rejected` entries carry a `CallerToken`.

### Implementation

- [X] T027 [US4] Create `NexusOps.AgentHost/Guardrails/ChatGuardrailOptionsValidator.cs` (`IValidateOptions<ChatGuardrailOptions>`), with messages exactly as in contracts/chat-guardrail-settings.md. Accumulate every failure, and validate proxies with `IPAddress.TryParse` or `IPNetwork.TryParse`. Register it with `TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ChatGuardrailOptions>, ChatGuardrailOptionsValidator>())` in `AddChatGuardrails`.
- [X] T028 [US4] Review every rejection path (T009, T011, T021) and the tally transitions (T020) against FR-011 and D9: event names, a `{Guardrail}`/`{CallerToken}` message template, no prompt and no raw address. Fix any gaps T026 exposes.

**Checkpoint:** every test in `NexusOps.Tests/AgentHost/ChatGuardrails/` passes.

---

## Phase 7: Polish & verification

- [X] T029 [P] README.md: document the `ChatGuardrails` settings (defaults, env-var forms, trusted-proxy guidance, per-instance versus shared scope) next to the existing Configuration and Session text, and the chat API's new 400 and 429 responses (FR-018).
- [X] T030 [P] CLAUDE.md:
  - in Configuration, add the `ChatGuardrails` section summary and startup validation;
  - in Current Build State, add a feature 018 bullet;
  - in the Tests bullet, update the count and coverage to the final run.
- [X] T031 Run `dotnet build NexusOps.deployable.slnf`, `dotnet test NexusOps.deployable.slnf` (record the total), `dotnet build NexusOps.IntegrationTests`, and the hermetic check: the `ChatGuardrails` tests pass with `REDIS`/`AZURE_*` variables unset.
- [X] T032 Live verification per quickstart.md §2 against the Aspire topology with real Azure AI settings: prompt cap, per-caller 429, the budget tripping, the Redis key value, the Redis stop and start (degraded/recovered logs, and the key catching up), and the dashboard metrics. Record the evidence in `specs/018-chat-cost-guardrails/summary.md`, without printing secrets. (**As done:** every item except the dashboard metrics was verified live. The metrics were not inspected by eye; they are covered by `GuardrailObservabilityTests` instead, as summary.md records.)
- [X] T033 Re-read every changed `.cs` file for leftover TODOs, and confirm that `/health`, `/alive` and the approval endpoints have no guardrail attached (grep `RequireRateLimiting` and `WithChatGuardrails`: the chat group only).

**Post-merge, not in this branch:** flip ISSUES.md SEC-3 to `fixed-in-#NN` (FR-018).

---

## Dependencies & Execution Order

- **Phase 1 → Phase 2 → stories.** T005 needs T002 and T003, and T007 needs T005 and T006.
- **US1 (T008–T009)** depends only on Phase 2.
- **US2 (T010–T013)** depends on Phase 2. T013 shares `ChatEndpoints.cs` with T009, so do them in sequence.
- **US3 (T014–T024)** depends on Phase 2:
  - T018 → T019;
  - T018 → T020 → T021 → T024;
  - T020 → T022 → T023.
- **US4 (T025–T028)** depends on US1–US3 for T026 (all four guardrails must exist). T025 and T027 depend only on Phase 2.
- **Polish** comes after all stories.

## Parallel Example

```text
Phase 2:  T002, T003, T004, T006 together; then T005; then T007
US3 tests: T014, T015, T016, T017 together (separate files)
US4:      T025 alongside any US3 implementation task
Polish:   T029, T030 together
```

## Implementation Strategy

1. **MVP:** Phases 1–4 (US1 and US2). This closes the per-request amplification and the single-caller loop, the two attacks SEC-3 names first.
2. **Increment:** Phase 5 (US3) adds the fail-closed backstop and the provider backpressure.
3. **Increment:** Phase 6 (US4) makes the guardrails operable.
4. **Polish:** docs, then full and live verification. The SEC-3 register flip follows the merge.
