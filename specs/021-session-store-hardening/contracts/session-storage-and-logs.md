# Contract: session storage format, store calls, and session logs

This is internal to AgentHost, but it is shared with whatever else reads the same Redis: operators,
`redis-cli`, a rolled-back older AgentHost. See [data-model.md](../data-model.md) for the outcome tables.

## Keys

| Key | Owner | Type |
|---|---|---|
| `nexusops:session:v2:{sessionId}` | this version | list of JSON `ConversationTurn`, oldest first |
| `nexusops:session:{sessionId}` | pre-021 versions only | hash (`absexp`, `sldexp`, `data`). This version never touches it |

## Store calls (`RedisSessionListStore`, the only code touching `IDatabase`)

| Operation | Redis | Atomic |
|---|---|---|
| Save | one `EVAL` of the script below | yes |
| Read | `LRANGE key 0 -1` | yes (a single command) |
| Refresh after a readable read | `EXPIRE key {window}` | n/a |
| Remove unreadable data, or delete | `DEL key` | n/a |

The save script. `ARGV[1]` = `MaxTurns`, `ARGV[2]` = window in seconds, `ARGV[3..]` = messages in
order:

```lua
redis.call('RPUSH', KEYS[1], unpack(ARGV, 3))
redis.call('LTRIM', KEYS[1], -tonumber(ARGV[1]), -1)
redis.call('EXPIRE', KEYS[1], ARGV[2])
return redis.call('LLEN', KEYS[1])
```

Guarantees:
- Saves on one session never lose each other's messages (FR-001).
- One save's messages are contiguous and in order (FR-002).
- Trimming and the window restart happen in the same step (FR-003).
- A failing RPUSH (`WRONGTYPE`) aborts the script before LTRIM or EXPIRE run.

Every call is bounded by `Session:StoreTimeoutMilliseconds` and never retried. A read and its follow-up
EXPIRE or DEL share one bound.

## `session.degraded` (Warning): shape unchanged

```text
session.degraded {SessionIdPrefix} {ErrorCategory} {HistoryLoadedBeforeFailure} {TurnCountLoaded} {Timestamp}
```

| Field | Meaning from this feature on |
|---|---|
| `SessionIdPrefix` | `SessionLogToken.For(sessionId)`, a hashed token, unchanged. Never the identifier, never conversation text |
| `ErrorCategory` | `timeout`, `connection`, `configuration` or `serialisation` (below) |
| `HistoryLoadedBeforeFailure` | read: `true` when LRANGE returned before the failure (unreadable data); otherwise `false`. Save and delete: always `false` |
| `TurnCountLoaded` | read: the number of elements LRANGE returned, when it returned; otherwise `0`. Save and delete: `0` |
| `Timestamp` | UTC time of the entry, unchanged |

| `ErrorCategory` | Source |
|---|---|
| `timeout` | the bound expired (`TimeoutException`), or StackExchange.Redis's own `RedisTimeoutException` |
| `serialisation` | unreadable stored data: an element failing to deserialise, or `WRONGTYPE` on the v2 key |
| `configuration` | auth/ACL faults: `RedisConnectionException` with `AuthenticationFailure`, or a server error starting `NOAUTH`, `WRONGPASS` or `NOPERM` |
| `connection` | any other store fault |

**Not logged:**
- a read whose request token was cancelled (the caller disconnected). It propagates as
  `OperationCanceledException`;
- the best-effort EXPIRE after a readable read, when it fails or runs out of time;
- the best-effort DEL after unreadable or wrong-type data, when it fails or runs out of time. The read
  has already logged its one `serialisation` entry;
- a delete whose request token was cancelled.

## Other session events (emitted by AgentService, unchanged in shape)

| Event | Level | Change |
|---|---|---|
| `session.created` | Information | none |
| `session.history_loaded` | Debug | none |
| `session.history_saved` | Debug | **emitted only when the store confirmed the save** (FR-013) |
