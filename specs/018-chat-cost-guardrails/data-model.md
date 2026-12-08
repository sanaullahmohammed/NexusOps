# Data Model: Cost Guardrails for the Chat Endpoint

No database or message contract changes. One configuration section, one in-process state object, one Redis key.

## ChatGuardrailOptions (configuration section `ChatGuardrails`)

| Field | Type | Default | Validation (startup, all failures reported together) |
|---|---|---|---|
| `MaxPromptLength` | int | 4000 | > 0 |
| `PerCallerPermitLimit` | int | 10 | > 0 |
| `PerCallerWindowSeconds` | int | 60 | > 0 |
| `MaxConcurrentRequests` | int | 10 | > 0 |
| `DailyTokenLimit` | long | 1000000 | > 0 |
| `TrustedProxies` | string[] | `[]` | each entry parses as an IP address or a CIDR network; a failure names the entry by index, e.g. `ChatGuardrails:TrustedProxies:1` |

The values are read once at startup. Changing them needs a restart.

## Caller (derived per request, never stored)

- **Identity:** `HttpContext.Connection.RemoteIpAddress`, after the Forwarded Headers middleware. It equals the forwarded client address only when the immediate peer is in `TrustedProxies`. A null address maps to the partition `"unknown"`.
- **Log form:** `CallerLogToken.For(address)`, the first 8 hex characters of SHA-256. It is never the raw address.

## Per-caller allowance (in-process, per instance)

A fixed-window counter for each caller partition: `PerCallerPermitLimit` permits per `PerCallerWindowSeconds`, with no queue. It is owned by the ASP.NET Core rate limiter. Idle partitions are reclaimed by the framework.

## Concurrency gate (in-process, per instance)

A single `ConcurrencyLimiter` with `PermitLimit = MaxConcurrentRequests` and `QueueLimit = 0`. A request holds a permit from the filter until the handler returns, on success or failure.

## Daily usage tally

### Shared (Redis)

| Key | Type | Written by | Expiry |
|---|---|---|---|
| `nexusops:chat-tokens:{yyyy-MM-dd}` (UTC date) | hash: one field per AgentHost instance (a per-process GUID), value = that instance's cumulative tokens today | every AgentHost instance, through one Lua script (max-set the caller's field, return the sum of all fields and the caller's stored value) | 2 days, set on first write |

Writes are idempotent: an instance always sends its whole cumulative count, and a lower or repeated value changes nothing. A restarted process gets a new field, and the old one still counts toward the day.

### Local view (`DailyTokenBudget`, in-process, per instance)

| Field | Meaning |
|---|---|
| `Day` | the UTC date the view describes |
| `Mine` | every token this instance has charged today, whether or not Redis has acknowledged it |
| `Confirmed` | the highest value Redis has acknowledged for this instance's field |
| `Others` | the day total minus this instance's field, as of the last acknowledged write |
| `LastRefreshed` | when the view was last refreshed from Redis; drives the 10 s staleness refresh |
| `Degraded` | true while the last Redis call failed; used only to log state transitions once |

**Derived:** `Total = Others + Mine`; `Exhausted = Total >= DailyTokenLimit`; the outage backlog is `Mine − Confirmed`.

### State transitions

| From | Event | To |
|---|---|---|
| any | the clock's UTC date ≠ `Day` | `{Day = today, Mine = Confirmed = Others = 0, Degraded = unchanged}`. Yesterday's unacknowledged usage is dropped. |
| any | `RecordAsync(n)` | `Mine += n`, then publish `Mine` |
| any | check with `LastRefreshed` older than 10 s | publish `Mine` (this is both the read and the backlog flush) |
| any | a publish succeeds | `Others = max(Others, DayTotal − InstanceTotal)`, `Confirmed = max(Confirmed, InstanceTotal)`. From Degraded: `Degraded = false`, and log `chat_guardrail.tally_recovered` with the backlog it carried. |
| Healthy | a publish fails or times out (250 ms) | `Degraded = true`; log `chat_guardrail.tally_degraded` once. `Mine` keeps counting, and the limit is still enforced. |
| Degraded | a publish fails | no change (no new log) |

## Token charge (per model invocation)

The first of these that applies:
1. `AgentResponse.Usage.TotalTokenCount`;
2. `InputTokenCount + OutputTokenCount`;
3. `ceil((input chars + response chars) / 4)`, minimum 1.

On an agent exception, the charge is `ceil(input chars / 4)`, minimum 1. "Input chars" counts every message sent: the session history plus the new prompt.
