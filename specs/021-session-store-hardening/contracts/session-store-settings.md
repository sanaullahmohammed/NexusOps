# Contract: `Session` configuration

The section keeps its two existing keys and gains one. Every key is optional, and its default applies
when it is absent. Environment-variable form: `Session__<Key>`.

```json
{
  "Session": {
    "MaxTurns": 20,
    "SlidingExpirationMinutes": 30,
    "StoreTimeoutMilliseconds": 1000
  }
}
```

| Key | Type | Default | Valid | Meaning |
|---|---|---|---|---|
| `MaxTurns` | int | 20 | ≥ 1 | Most **messages** kept per session; the oldest are dropped first. Unchanged |
| `SlidingExpirationMinutes` | int | 30 | ≥ 1 | Inactivity window. A save, or a read whose data is all readable, restarts it. Unchanged |
| `StoreTimeoutMilliseconds` | int | 1000 | 1–60000 | **New.** The most time any one session store call (read, save or delete) may take before it is abandoned. A read cut off by it reports the store unavailable. A save cut off by it is logged and reported unconfirmed. Neither is retried |

## Startup validation

AgentHost refuses to start (`ValidateOnStart`), naming the key:

| Condition | Failure |
|---|---|
| `StoreTimeoutMilliseconds` is `0`, negative, or above `60000` | `OptionsValidationException`, with `Session:StoreTimeoutMilliseconds must be an integer between 1 and 60000.` |
| `StoreTimeoutMilliseconds` is not an integer (`abc`, `1.5`) | `InvalidOperationException` from binding, `Failed to convert configuration value '<v>' at 'Session:StoreTimeoutMilliseconds' to type 'System.Int32'.` |
| `MaxTurns` or `SlidingExpirationMinutes` ≤ 0 | unchanged from 002/003: `Session:<Key> must be a positive integer.` |

## Semantics and guidance

- **Per call, not per chat.** A chat on an existing session waits on the store at most twice on its
  request path: once for the read, whose follow-up EXPIRE or DEL shares the read's bound, and once for
  the save. A stalled store therefore costs it at most two bounds. The daily token tally's own calls
  are separate, at 250 ms each (feature 018).
- **A cut-off save may still land.** The store client has usually already sent the command. "Unconfirmed"
  means the outcome is unknown, not that the save was lost ([research.md](../research.md) D5).
- **Headroom.** A healthy local round trip is under a millisecond. The default leaves room for a store
  on another host and for the first call after a restart. Raise the value for a distant store; lowering
  it below a few hundred milliseconds risks cutting off healthy calls (ISSUES.md QUA-8 saw 250 ms trip
  once on a cold start).
- StackExchange.Redis's own `AsyncTimeout` (5 s) is unchanged. It stays the backstop that eventually
  frees an abandoned call. It also caps the bound in practice. During a stall the client fails a command
  after about 5 s ([research.md](../research.md) E4), so a bound above about 5000 adds little. The call
  then ends as a `timeout` all the same, because the client's `RedisTimeoutException` is a
  `TimeoutException`.
