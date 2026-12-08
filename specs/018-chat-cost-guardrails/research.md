# Research: Cost Guardrails for the Chat Endpoint

Each decision was checked against the package versions this repository actually resolves: .NET 10 (`Microsoft.AspNetCore.App.Ref` 10.0.12), `Microsoft.Agents.AI` 1.28.0, `Microsoft.Extensions.AI` 10.11.0, `Aspire.StackExchange.Redis.DistributedCaching` 13.6.5, and StackExchange.Redis 2.13.17. Facts marked **verify in implementation** are pinned by a test there, not assumed.

## D1. Per-caller allowance: ASP.NET Core rate limiting, one endpoint policy

**Decision.** Use the built-in rate limiter (`AddRateLimiter` and `UseRateLimiter`, in the shared framework, so no new package).
- Add a named policy, `chat-per-caller`: a fixed-window limiter partitioned by `HttpContext.Connection.RemoteIpAddress`, with permit limit and window from configuration, and `QueueLimit = 0`.
- Attach it to the `/api/chat` group only, with `RequireRateLimiting`.
- `OnRejected` writes a 429 ProblemDetails. It reads `Retry-After` from the lease's `MetadataName.RetryAfter`, rounds up to whole seconds with a minimum of 1, and records the log line and metric (D9).

**Rationale.**
- The policy is endpoint-scoped, so `/health`, `/alive` and the approval endpoints are untouched (FR-013), with no path-sniffing in a global limiter.
- A fixed window supplies `RetryAfter` metadata natively.
- The middleware runs before the endpoint handler, so a malformed-request flood is throttled too (spec, Edge Cases).
- A null remote address (possible only in exotic hosting) partitions to the constant `"unknown"`, so it is limited rather than exempt.

**Alternatives considered.**
- *Sliding window.* Smoother, but its `RetryAfter` is less meaningful, and smoothing a 10-per-minute demo default adds nothing.
- *Token bucket.* Same reasoning.
- *A global limiter keyed by path.* It would put chat-specific logic into every request and needs a `NoLimiter` branch for everything else.

## D2. Concurrency ceiling and daily budget: one endpoint filter, not the rate-limiter policy

**Decision.** A `ChatGuardrailFilter` (`IEndpointFilter`) on the `/api/chat` group runs after the per-caller policy and before the handler:
1. **Concurrency.** It tries to acquire a lease from a singleton `ConcurrencyLimiter` (`PermitLimit` = the configured ceiling, `QueueLimit = 0`) with `AttemptAcquire` and holds it across `next(context)`. On failure it returns 429 with `Retry-After: 1`, because the concurrency limiter supplies no retry metadata and a waiting slot frees within one request's duration.
2. **Daily budget.** If the daily tally (D4) is exhausted, it returns 429 with `Retry-After` set to the seconds until the next UTC midnight, rounded up, minimum 1.

**Rationale.**
- A rate-limiter policy maps to exactly one `RateLimiter` per partition, and chaining a per-IP limiter with a process-wide one inside a partition factory would let the partitioned limiter's idle-partition cleanup dispose the shared instance.
- A filter keeps the global limits as plain singletons with an explicit order: per-caller → concurrency → budget → prompt validation (spec, Assumptions).
- Concurrency is checked before the budget so a budget check can never be raced by more than the concurrency ceiling (spec, Edge Cases: overshoot).

**Alternatives considered.**
- *`GlobalLimiter` built with `PartitionedRateLimiter.CreateChained`.* Rejected for the scoping reason in D1.
- *`SemaphoreSlim`.* Same semantics, but `ConcurrencyLimiter` reports statistics and matches D1's vocabulary.

## D3. Prompt length: validated in the handler, next to the empty check

**Decision.** In `ChatEndpoints`, immediately after the existing null/whitespace check, reject `request.Prompt.Length > MaxPromptLength` with `Results.ValidationProblem` on `prompt`, stating the maximum.

**Rationale.**
- It has the same shape and position as the existing check (FR-001, FR-002), so a rejected prompt never reaches `IAgentService` and so never touches a session or the store.
- Length means UTF-16 characters as received (`string.Length`), which is simple, predictable and documented. Grapheme counting buys nothing for a cost cap.

**Alternatives considered.**
- *Kestrel `MaxRequestBodySize`.* It is a byte limit across the whole JSON body, gives a non-ProblemDetails 413, and has no field-level message.
- *Token-counting the prompt.* That needs a tokenizer dependency; characters bound tokens well enough for a cap.

## D4. Daily tally: idempotent per-instance counts in Redis, with an in-process view (clarified; revised during live verification)

**Decision.** `DailyTokenBudget` (a singleton) owns a local view `{Day, Mine, Confirmed, Others}`; data-model.md has the fields and transitions.
- **Exhausted check:** `Others + Mine >= DailyTokenLimit` for today. The check reads only memory, so there is no Redis call on the hot path.
- **Shared shape:** `nexusops:chat-tokens:{yyyy-MM-dd}` is a hash with one field per AgentHost process, a GUID minted at startup. Each field holds that process's cumulative tokens for the day.
- **Publish:** `ITokenTallyStore.PublishAsync(day, instance, Mine)` runs one Lua script. The script raises the field to `Mine` if that is higher, sets a 2-day `EXPIRE` on the first write, and returns `{sum of all fields, the stored field}`. Two paths call it:
  - `RecordAsync(tokens)` does `Mine += tokens`, then publishes.
  - The staleness refresh, run when the view is more than 10 s old at check time, also publishes. Publishing doubles as the read, and it carries any outage backlog.
- **On success:** `Others = max(Others, sum − stored)` and `Confirmed = max(Confirmed, stored)`. Using max keeps out-of-order replies safe.
- **On failure or timeout:** nothing is lost, because `Mine` already holds the usage. A single `chat_guardrail.tally_degraded` warning is logged on the transition.
- **Recovery:** the next successful publish, from a charge *or* the refresh, carries everything (FR-014) and logs `chat_guardrail.tally_recovered` with the backlog size. The refresh path matters: once the local count exhausts the budget, every chat is refused before it is charged, so the refresh is the only write left.
- **Rollover:** when `TimeProvider` reports a new UTC day, the view resets. Yesterday's unacknowledged usage is dropped (spec, Edge Cases).
- **Timeout:** every Redis call is wrapped in `WaitAsync(250 ms)`. StackExchange.Redis's default backlog policy queues commands while reconnecting, until its own timeout (5 s), and that must not add 5 s to every chat during an outage.

**Revision (2026-12-08, live verification, T032).** The planned design used `INCRBY` deltas: send `PendingLocal + tokens`, and on failure return the amount to `PendingLocal`. A live drill showed the flaw: Redis was paused with `docker pause` while chatting, then unpaused. A command abandoned at 250 ms is *not* cancelled. StackExchange.Redis has already written it to the socket, so it still executes when the server resumes. Each later attempt then re-sent the whole cumulative backlog on top of the ones that eventually landed. True usage was 24557 tokens, and Redis recorded 63340 (2.6×). A brief Redis stall could have blocked chat for the rest of the day.

The fix makes every write idempotent instead of trying to know whether a timed-out write landed, which is not knowable. The same drill on the revised design ended at exactly A + the logged backlog (24716 = 4959 + 19757). It is pinned by `DailyTokenBudgetTests.AWriteThatLandsAfterItWasAbandoned_IsNeverCountedTwice`. The same drill also found the refresh-path gap above, pinned by `WhileExhausted_ARefreshAfterRecovery_FlushesTheBacklog`.

**Store.** `RedisTokenTallyStore` uses the `IConnectionMultiplexer` that `AddRedisDistributedCache` already registers as a singleton (the Aspire 13.6.5 XML docs say so explicitly). There is no new connection, package, or AppHost change. `IDistributedCache` cannot do it: it has no atomic read-modify-write, and get-then-set would lose concurrent instances' updates.

**Rationale.**
- The script is atomic across instances, and keying by UTC date makes the reset free.
- Cumulative max-set writes make retries, duplicates and late-landing writes harmless.
- The in-memory hot path keeps the check cheap and Redis-independent.
- Local counting honours "no 5xx when Redis is down" while still enforcing the ceiling (clarification 2026-12-08).

**Alternatives considered.**
- *`INCRBY` deltas.* This was the original choice. It over-counts when a timed-out write lands late; see the revision above.
- *Read Redis on every check.* It adds a round trip per chat and an outage-time stall.
- *A Lua script doing check-and-increment.* That fails closed with Redis down, which contradicts the clarification.
- *A periodic background flush timer.* The charge and refresh paths are enough, without a hosted service.

## D5. Token accounting

**Decision.** After `_agent.RunAsync` in `AgentService.SendAsync`:
- charge `response.Usage.TotalTokenCount`;
- else `InputTokenCount + OutputTokenCount` when either is present;
- else a size estimate: `ceil((sum of input message chars + response chars) / 4)`, minimum 1.

On an agent exception, charge the input-side estimate. **Also on cancellation** (added 2026-12-08, analyze finding U1): a call cut off by a caller disconnect is charged the same estimate before the `OperationCanceledException` is rethrown. Otherwise send-then-disconnect would spend billed tokens past the budget. It is pinned by `UsageAccountingTests.ACallTheCallerCancels_IsChargedAnInputEstimate_AndStillSurfacesAsCancellation`. Recording runs with `CancellationToken.None`, like `PersistAsync`: a model call that has been paid for is counted even if the caller disconnected. It never throws: tally failures are absorbed by D4.

**Rationale.**
- **Verify in implementation:** `Microsoft.Extensions.AI`'s `FunctionInvokingChatClient`, which `AsAIAgent` puts in the pipeline, sums `UsageDetails` across tool-calling round trips into the final response. Its XML docs reference `AddUsageTags(Activity, UsageDetails)` for the aggregate. A test builds a real `ChatClientAgent` over a fake `IChatClient` that returns a function call (usage A) and then a final answer (usage B), and asserts `AgentResponse.Usage` = A + B. If that test shows no aggregation, the recorder must sum per-message usage instead. **Confirmed (2026-12-08):** `UsageAccountingTests.ARealChatClientAgent_SumsUsageAcrossToolCallingRoundTrips` passes. A tool-call turn (15 tokens) followed by an answer (27) yields `AgentResponse.Usage.TotalTokenCount == 42` on `Microsoft.Agents.AI` 1.28.0.
- The ~4 characters per token heuristic over-counts rather than under-counts typical English text, which is the safe side for a fail-closed ceiling.
- Charging failed and cancelled calls matters because the provider can still bill input tokens for them. Over-charging a call that never reached the provider is the safe direction.

**Spec alignment.** The spec's Edge Cases bullet "Agent failure … its token usage is recorded if the provider reported any" is tightened to "charged an input-size estimate". That is the conservative reading of FR-006's "never zero" rule. It is updated in spec.md alongside this plan.

## D6. Trusted proxies: Forwarded Headers middleware with emptied defaults

**Decision.** Configure `ForwardedHeadersOptions`:
- `ForwardedHeaders = XForwardedFor`, with `ForwardLimit = 1`;
- **`KnownProxies.Clear()` and `KnownIPNetworks.Clear()`**, then add each `TrustedProxies` entry: an IP address into `KnownProxies`, a CIDR range into `KnownIPNetworks` (`System.Net.IPNetwork`).

`app.UseForwardedHeaders()` runs first in the pipeline, before `UseRateLimiter`, so the per-caller partition sees the rewritten `RemoteIpAddress`.

**Rationale.**
- ASP.NET Core's defaults trust loopback (`KnownIPNetworks` contains 127.0.0.0/8, and `KnownProxies` contains `::1`). Without clearing them, any local process could spoof `X-Forwarded-For`, and the spec requires "no proxies are trusted by default" (FR-004).
- **Implementation finding (2026-12-08):** clearing both lists is *not* enough. With `KnownProxies` and `KnownIPNetworks` both empty, the middleware trusts **every** sender. A probe on .NET 10 showed `X-Forwarded-For: 203.0.113.7` from loopback rewriting `RemoteIpAddress` to `203.0.113.7`, while an unrelated configured proxy (10.9.9.9) made the same header be ignored. `PerCallerRateLimitTests.WithNoTrustedProxy_AForwardedAddressIsIgnored_EvenFromLoopback`, written before the code, caught it. So an empty `TrustedProxies` sets `ForwardedHeaders = None`, switching processing off. Only a non-empty list enables `XForwardedFor`.
- `KnownNetworks` is obsolete in .NET 10. `KnownIPNetworks` is its replacement (verified in the 10.0.12 reference XML).
- `ForwardLimit = 1` uses only the address added by the nearest trusted proxy, so a client cannot pre-seed the header chain.
- Rewriting `RemoteIpAddress` app-wide is harmless: no other AgentHost code reads it.

**Alternatives considered.**
- *Reading `X-Forwarded-For` by hand inside the partition key.* It duplicates framework logic and its spoofing rules.

## D7. Configuration and startup validation

**Decision.** Add a new `ChatGuardrails` section bound to `ChatGuardrailOptions`:

| Key | Type | Default |
|---|---|---|
| `MaxPromptLength` | int | 4000 |
| `PerCallerPermitLimit` | int | 10 |
| `PerCallerWindowSeconds` | int | 60 |
| `MaxConcurrentRequests` | int | 10 |
| `DailyTokenLimit` | long | 1000000 |
| `TrustedProxies` | string[] | empty |

It is validated by `ChatGuardrailOptionsValidator : IValidateOptions<ChatGuardrailOptions>` with `ValidateOnStart()`, the 013 pattern. The validator reports every invalid key in one failure: each numeric value must be > 0, and each `TrustedProxies[i]` must parse with `IPAddress.TryParse` or `IPNetwork.TryParse`.

The rate-limiter, concurrency and forwarded-header options are built from the validated `IOptions<ChatGuardrailOptions>` at startup. Values are read once, and a configuration reload does not change limits mid-flight; that is documented.

**Rationale.** It matches `ConversationSessionOptions` and `AzureAIOptions`. A custom validator, rather than DataAnnotations, is needed to name every bad proxy entry by index, and it keeps one style with 013.

## D8. Where the code lives (Principle V)

**Decision.** A new folder, `NexusOps.AgentHost/Guardrails/`:
- `ChatGuardrailOptions` and `ChatGuardrailOptionsValidator`;
- `ChatGuardrailServiceExtensions` (`AddChatGuardrails`, `UseChatGuardrails`, and `WithChatGuardrails` for the route group);
- `ChatGuardrailFilter`, `DailyTokenBudget` and `IDailyTokenBudget`, `ITokenTallyStore` and `RedisTokenTallyStore`;
- `ChatGuardrailMetrics` and `CallerLogToken`.

**Rationale.** Nothing in it knows about orders, inventory or products. It guards a generic chat endpoint, so the orchestration core stays domain-agnostic. Keeping it in one folder keeps `Program.cs` to three calls.

## D9. Observability (Principle VI, FR-011, FR-012)

**Decision.**
- **Meter:** `NexusOps.AgentHost.ChatGuardrails`, registered from AgentHost with `builder.Services.AddOpenTelemetry().WithMetrics(m => m.AddMeter(...))`. That builder call is additive, so `NexusOps.ServiceDefaults` stays unchanged and still registers no custom meters.
- **Instruments:**
  - counter `nexusops.chat.guardrail.rejections`, with tag `guardrail` ∈ {`prompt_length`, `per_caller`, `concurrency`, `daily_budget`};
  - counter `nexusops.chat.tokens` (tokens charged);
  - observable gauge `nexusops.chat.tokens.today` (the local view's total for today).
- **Logs:** `chat_guardrail.rejected {Guardrail} {CallerToken}` at Information, plus `chat_guardrail.tally_degraded` and `chat_guardrail.tally_recovered` at Warning and Information, on state transitions only.
- **Caller token:** `CallerToken` is a SHA-256-prefix token of the caller address, the same derivation as `SessionLogToken`. It is a separate `CallerLogToken` type so session tokens and caller tokens are not confused in queries. Prompt text is never logged.

## D10. Testing approach (FR-017)

All tests are in `NexusOps.Tests/AgentHost/ChatGuardrails/`, offline and with no Redis:
- **Endpoint tests:** a loopback `WebApplication.CreateSlimBuilder` host, the 013 `ApprovalTimeoutTests` pattern, with a fake `IAgentService` that counts calls and can block on a `TaskCompletionSource` for the concurrency tests.
- **Two callers on loopback:** configure `TrustedProxies = ["127.0.0.1"]` and send distinct `X-Forwarded-For` values. A second test pins that the header is ignored when no proxy is trusted.
- **Clock:** a test-only `ManualTimeProvider` that can be advanced, so midnight resets and `Retry-After` are deterministic. `FixedTimeProvider` cannot advance.
- **Tally:** `FakeTokenTallyStore`, in-memory, with a switch that makes every call fail or hang past 250 ms, to drive the outage and recovery paths.
- **Validator:** unit tests in the 013 `AzureAIOptionsValidationTests` style.
- **Usage aggregation:** the D5 test with a real `ChatClientAgent` over a fake `IChatClient`.
- **`RedisTokenTallyStore`** is a thin adapter verified live through `quickstart.md`, not unit-tested. The integration suite removes `redis` from its topology.

**Impact on existing tests:** `AgentService` gains an `IDailyTokenBudget` dependency, so `AgentServiceTests` and `AgentServiceToolsInvokedTests` construct it with a no-op budget double.
