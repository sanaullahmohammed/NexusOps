# Data Model: Session Store Hardening

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md) | **Research**: [research.md](research.md)

Nothing here reaches the HTTP contract, which is unchanged (FR-007). The shapes below are what is
stored in Redis, what is configured, and what is logged.

## Conversation session (stored)

| Attribute | Value |
|---|---|
| Key | `nexusops:session:v2:{sessionId}`. `sessionId` is a canonical hyphenated GUID, validated upstream by `AgentService.IsWellFormed` (D4) |
| Redis type | list |
| Elements | one **stored message** each, oldest first |
| Length | at most `Session:MaxTurns` elements (default 20). The cap counts messages, not exchanges (D9) |
| Expiry | `Session:SlidingExpirationMinutes × 60` s (default 30 min). Every save restarts it, and so does every read whose elements all parse. A read that finds unreadable data never does (FR-008, D3) |
| Absence | Redis deletes an empty list, so "no key" means **Missing**. An empty-but-existing session is no longer representable (D9) |

## Stored message (one list element)

The JSON serialisation of the unchanged record
`ConversationTurn(string Role, string Content, DateTimeOffset Timestamp)`, written with
`JsonSerializerDefaults.Web`:

```json
{"role":"user","content":"Show me all delayed orders","timestamp":"2026-12-08T18:00:00+00:00"}
```

- `role` is `"user"` or `"assistant"`.
- Element order is append order. One save appends its messages in one atomic command, so a turn's pair
  is always contiguous (FR-002).
- An element that does not deserialise to `ConversationTurn` is **unreadable data**.

## Legacy session (read by nothing)

| Attribute | Value |
|---|---|
| Key | `nexusops:session:{sessionId}`, the pre-feature `IDistributedCache` entry (`InstanceName` is empty) |
| Redis type | hash, with `absexp` = `-1`, `sldexp` = `18000000000` (30 min in ticks), and `data` = a UTF-8 JSON array of `ConversationTurn` |
| Lifecycle | never read, written, refreshed or deleted by this version. It expires within one window of its last pre-deploy use (FR-008, D4) |

## Store time bound (configuration)

| Attribute | Value |
|---|---|
| Key | `Session:StoreTimeoutMilliseconds` (env: `Session__StoreTimeoutMilliseconds`) |
| Type | `int`, in milliseconds |
| Default | `1000` |
| Valid range | `1`–`60000` (`[Range]`, `ValidateOnStart`) |
| Invalid | a zero, negative or out-of-range value fails validation; a non-integer fails binding. Both stop startup and name the key (D7, [contracts/session-store-settings.md](contracts/session-store-settings.md)) |
| Applies to | every store call: read (LRANGE, plus the best-effort EXPIRE within the remainder of the same bound), save (one script call), delete |

## Read outcome mapping (`GetHistoryAsync` → `HistoryResult`)

| What happened | Outcome | Logged | Follow-up call |
|---|---|---|---|
| LRANGE returned elements, all parsed | **Found** | nothing (AgentService logs `session.history_loaded`) | best-effort EXPIRE within the remaining bound |
| LRANGE returned nothing | **Missing** | nothing | none |
| An element failed to parse, or LRANGE hit `WRONGTYPE` | **Missing** | `session.degraded` `serialisation` | best-effort DEL within the remaining bound; **never** EXPIRE |
| The bound expired | **Unavailable** | `session.degraded` `timeout` | none, and no retry |
| Auth/ACL fault | **Unavailable** | `session.degraded` `configuration` | none |
| Any other store fault | **Unavailable** | `session.degraded` `connection` | none |
| The request's token was cancelled | exception propagates | nothing | none |

## Save outcome mapping (`AppendTurnsAsync` → confirmed or not, FR-013)

| What happened | Returns | Logged by the store |
|---|---|---|
| The script returned | `true` (confirmed) | nothing (AgentService logs `session.history_saved`, **only now**) |
| No messages to append | `true` (nothing to do) | nothing |
| The bound expired | `false`: outcome unknown, and the save may still land later (D5) | `session.degraded` `timeout` |
| `WRONGTYPE` on the v2 key | `false` | `session.degraded` `serialisation` |
| Auth/ACL fault | `false` | `session.degraded` `configuration` |
| Any other store fault | `false` | `session.degraded` `connection` |

A save never throws and is never retried. It runs under `CancellationToken.None`, as today.

## Session lifecycle

```text
absent --save--> live list --(no successful read or save for one window)--> expired (absent)
live list --save--> live list            (append, trim to the cap, window restarted: one atomic step)
live list --readable read--> live list   (window restarted by the best-effort EXPIRE)
live list --unreadable read--> deleted (best-effort DEL), or left to expire without a restart
legacy hash --deploy--> ignored --one window--> expired
```

A turn whose read reports **Missing** continues under a newly minted identifier. Its save goes to the
new key and never to the old one (FR-008).
