# Feature 018: live verification record (T032)

**Date:** 2026-12-08.

**Topology:** `dotnet run --project NexusOps.AppHost` (Aspire 13.6.5) on WSL2, with Docker-provisioned Redis, RabbitMQ and PostgreSQL. Real Azure AI Foundry settings came from user secrets plus the `AZURE_AI_FOUNDRY_API_KEY` fallback. No secret values were printed.

AgentHost's port came from the DCP proxy (`http://localhost:5186`), and its stdout from DCP's capture file. Guardrail settings were passed as `ChatGuardrails__*` environment variables on the AppHost, and they reached `agent-host`.

## Run 1: prompt cap, per-caller limit, budget

Settings: `MaxPromptLength=50`, `PerCallerPermitLimit=3`, `PerCallerWindowSeconds=60`, `DailyTokenLimit=3000`.

| Request | Result |
|---|---|
| 51-character prompt | `400`, `errors.prompt = ["The prompt must be at most 50 characters long."]` |
| chat 1 | `200`, `toolsInvoked = ["investigate_order_anomaly"]` |
| chat 2 | `429` "Daily model budget exhausted.", `Retry-After: 23731` (seconds to 00:00 UTC at 17:24 UTC) |
| chats 3–4 | `429` "Too many chat requests.", `Retry-After: 60`, detail names "3 requests for the current 60-second window" |

Observations:
- **The 400 used a per-caller permit.** The rate limiter runs before the handler (research D2), so the prompt-cap request was one of the caller's 3.
- **One agent turn cost 4958 tokens,** more than the whole 3000 test budget: system prompt, a tool round trip and the tool output. Redis held 4958, with a TTL of about 2 days. The quickstart's suggested 3000 is therefore "trip on the second call", which is still a valid test.

## Run 2: Redis outage drill, original `INCRBY` design (failed, design changed)

Settings: `PerCallerPermitLimit=100`, `DailyTokenLimit=20000`. Redis was stalled with `docker pause`, which makes it hang rather than refuse.

- **Chat stayed up:** every chat during the pause returned `200`, with no 5xx. One `chat_guardrail.tally_degraded` was logged (`System.TimeoutException`, the 250ms cut-off). The budget then tripped from the local count: `429` in 0.27s.
- **The tally over-counted:** after `docker unpause`, Redis read **33996**, then **63340** after the next request. True usage was 9885 + 14672 = **24557**, so the tally was **2.6× too high**.
  - **Cause:** a command abandoned at 250ms is not cancelled. StackExchange.Redis has already written it to the socket, so it executes when Redis resumes. Each attempt re-sent the whole cumulative backlog, and the abandoned copies landed too.
- **A second gap:** once the local count exhausts the budget, every chat is refused *before* it is charged. The backlog could therefore only reach Redis through a refresh, which originally only did `GET`.

**Fix:**
- Writes are now idempotent. The tally is a hash with one field per process, each holding that process's cumulative count, and a Lua script raises a field only to a higher value (research D4, revision).
- The staleness refresh publishes the cumulative count, so it carries the backlog too.
- Regressions are pinned by `DailyTokenBudgetTests.AWriteThatLandsAfterItWasAbandoned_IsNeverCountedTwice` and `WhileExhausted_ARefreshAfterRecovery_FlushesTheBacklog`.

## Run 3: Redis outage drill, revised design (passed)

Same settings. Today's old string key, a leftover of run 2, was deleted first. Script: `drill.sh` in the session scratchpad. Every chat was "Show me delayed orders".

| Step | Result |
|---|---|
| A, Redis up | `200` in 4.5s; tally hash `{<instance>: 4959}`, TTL 172800s |
| `docker pause` redis | |
| B–E, Redis paused | `200` each, in 7–10s; one `tally_degraded` ("counting locally from 4959 tokens") |
| F, Redis paused | `429` "Daily model budget exhausted." in **14ms**, from the local count |
| `docker unpause` | tally `14847` (abandoned writes landed, harmlessly) |
| G, 11s later | `429` in 23ms; `tally_recovered … added 19757 locally counted tokens`; tally **24716** |

**24716 = 4959 + 19757**: the shared tally equals exactly the usage this instance charged, with no double counting.

`chat_guardrail.rejected daily_budget 12CA17B4` lines carry the hashed caller token only. No prompt and no address appear in any guardrail log line.

## Notes and follow-ups

- **Overshoot is expected:** E was admitted at about 19.8k of 20k and spent about 4.9k. This is spec Edge Cases' "Overshoot": the check runs before the cost is known.
- **Paused-Redis chats take 7–10s rather than 4.5s:** one `session.degraded … timeout` per chat. This is the existing session store (features 2/3) waiting out StackExchange.Redis's own timeout, not the guardrail, whose calls are capped at 250ms. It is out of scope here and a candidate ISSUES.md entry.
- **Startup blip:** right after boot, the first publish (cold TLS connection plus first `EVAL`) exceeded 250ms once, logging a `tally_degraded` and `tally_recovered (added 0)` pair. It is harmless, but it is a spurious warning on startup. Possible follow-up: warm the connection or script at startup.
- **Metrics:** the dashboard's Metrics view was not inspected by eye in this run. The instruments' names, tags and values are covered by `GuardrailObservabilityTests` (a `MeterListener` on the real meter), and the meter is registered with OpenTelemetry in `Program.cs`.
- **Side effects:**
  - Each AppHost run's `webfrontend-installer` rewrote `frontend/package-lock.json`, which was restored with `git checkout`.
  - One verification command echoed the local, Aspire-generated *dev* Redis container password in an error message. It is not an Azure credential and is scoped to the local container. Later commands passed it through `REDISCLI_AUTH`. Rotating it means removing the AppHost's generated `Parameters:redis-password` user secret, if one is stored.

## Test totals

`dotnet test NexusOps.deployable.slnf`: **249/249**, of which 49 are new feature-018 tests. The count includes the post-analyze fix that charges cancelled calls (U1). They are hermetic: the guardrail tests also pass with every `AZURE*` variable unset. `dotnet build NexusOps.IntegrationTests` compiles. The only build warning is the known ASPIRE010.
