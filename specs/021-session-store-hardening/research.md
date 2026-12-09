# Research: Session Store Hardening

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md) | **Date**: 2026-12-08

The research ran as a separate lane on a detached worktree at `1171afb` (master). It used a throwaway
`redis:7-alpine` (7.4.7) container and scratch .NET programs against the restored packages:
- Aspire.StackExchange.Redis(.DistributedCaching) 13.6.5;
- StackExchange.Redis 2.13.x;
- Microsoft.Extensions.Caching.StackExchangeRedis 10.0.14.

Every empirical claim below cites a transcript in [Evidence](#evidence). The clarification session of
2026-12-08 fixed three inputs:
- a 1 s default bound;
- legacy and unreadable sessions treated as expired, with a read never restarting their window
  (FR-008);
- no per-session serialisation.

## D1. The store shares the tally's `IConnectionMultiplexer`, through `AddRedisClient`

**Decision.**
- In `Program.cs`, replace `builder.AddRedisDistributedCache("redis")` with
  `builder.AddRedisClient("redis")`.
- In `NexusOps.AgentHost.csproj`, swap the package `Aspire.StackExchange.Redis.DistributedCaching`
  13.6.5 for `Aspire.StackExchange.Redis` 13.6.5. It was already a transitive dependency.
- `RedisConversationStore` stops using `IDistributedCache`. Its Redis side takes the
  `IConnectionMultiplexer` that `RedisTokenTallyStore` already receives (`RedisTokenTallyStore.cs:12`).

**Rationale.**
- Feature 018 designed for one shared multiplexer.
- `IDistributedCache` cannot express an atomic list append, which is the point of this feature.
  `grep` finds no other consumer of it.
- Both registrations add the same Redis health check, named `StackExchange.Redis` and **untagged**
  (E1). `ServiceDefaults/Extensions.cs:88-92` filters `/health` to `ready`-tagged checks, so AgentHost's
  deliberate exclusion of Redis from readiness (CLAUDE.md, "Health endpoints") is unchanged.
- Both registrations also wire the same StackExchange.Redis OpenTelemetry instrumentation.

**Alternatives considered.**
- **Keep `AddRedisDistributedCache` and inject the multiplexer.** Rejected: it works, but leaves an
  unused `IDistributedCache` and package behind, as a trap for the next reader.
- **Add `AddRedisClient` beside it.** Rejected: E1 shows **two** multiplexer registrations resolving to
  two distinct instances, so the tally and the store could silently sit on different connections.

## D2. A save is one Lua script: RPUSH, LTRIM, EXPIRE

**Decision.** The whole save is one `EVAL`, sent with `IDatabase.ScriptEvaluateAsync(string, keys,
values)`, the same call `RedisTokenTallyStore.cs:36` makes:

```lua
redis.call('RPUSH', KEYS[1], unpack(ARGV, 3))
redis.call('LTRIM', KEYS[1], -tonumber(ARGV[1]), -1)
redis.call('EXPIRE', KEYS[1], ARGV[2])
return redis.call('LLEN', KEYS[1])
```

The arguments:
- `ARGV[1]` is `MaxTurns`;
- `ARGV[2]` is `SlidingExpirationMinutes × 60`;
- `ARGV[3..]` holds one JSON string per message, in order.

**Rationale.**
- A script runs atomically with respect to every other client, which gives FR-001 and FR-003.
- One RPUSH of `[user, assistant]` is a single command, so the pair is contiguous whatever else runs
  (FR-002).
- LTRIM counts **messages**, which is today's cap.
- On a runtime error the script **aborts at the failing call**. The failable write comes first, so
  nothing after it runs. E3: against a hash, the script left the TTL untouched.
- Plain `EVAL` of the ~200-byte text carries no SHA cache, so a Redis restart cannot cause `NOSCRIPT`.
- E5 verified the script against real Redis:
  - a paused overlap kept both pairs;
  - 100 concurrent rounds had 0 bad;
  - with a cap of 6 after 15 pair-saves, the newest 3 pairs were kept.

**Alternatives considered.**
- **MULTI/EXEC.** Rejected. A runtime error inside EXEC does not stop the remaining commands. E3: on a
  hash key, RPUSH and LTRIM failed with `WRONGTYPE` and **EXPIRE still ran**, restarting the window of a
  record the write could not touch. That is the stuck-session failure FR-008 forbids.
- **WATCH with an optimistic retry.** Rejected: it retries, which FR-005 rules out, and doubles the
  round trips.
- **GET/append/SET.** Rejected: that is today's code, and it is REL-2. E8 reproduces the loss.

## D3. A read is LRANGE, then a parse, then EXPIRE only when every element parsed

**Decision.** The read runs in this order:
1. `LRANGE key 0 -1`. An empty reply means **Missing**: Redis deletes an empty list (E5).
2. Deserialise every element into `ConversationTurn`. If all parse, the result is **Found**.
3. If the read was Found, issue `EXPIRE key ttl` as a best-effort second call within **what remains of
   the read's single bound**. If the EXPIRE fails or runs out of time, the read is still Found and
   nothing is logged. The save that follows restarts the window anyway.
4. If any element fails to parse (`JsonException`), or LRANGE meets `WRONGTYPE`, the result is
   **Missing**:
   - `session.degraded` is logged with category `serialisation` (D8);
   - a best-effort `DEL` is sent within the remaining bound;
   - **there is never an EXPIRE.**

**Rationale.**
- Clarified FR-008 says reading a legacy or unreadable record must never restart its window. An atomic
  LRANGE+EXPIRE script would refresh the record before C# could parse it. So the refresh has to follow
  the parse.
- The window is no longer refreshed by a failing read, so the record ages out within one window. That
  gives FR-008's correctness without the DEL. The DEL only makes the record vanish at once, and keeps a
  client that holds on to the old id from logging on every turn.
- One bound across both calls keeps US2's "at most one bound per read".
- Today's read also restarts the window. E2: `IDistributedCache.Get` pushed a 100 s TTL back to 30 min.
  So a successful read keeps today's sliding semantics, as the Expiry edge case requires.

**Alternatives considered.**
- **An atomic LRANGE+EXPIRE script.** Rejected: it violates FR-008 for unreadable data.
- **A partial history that skips unreadable elements.** Rejected: it can split a pair, and the bad
  element keeps every later turn degraded.
- **Validating JSON in Lua with `cjson`.** Rejected: it cannot check the `ConversationTurn` shape, and it
  is fragile.

**Accepted risk.** A best-effort DEL racing an in-flight save on the same unreadable session can drop
that save's messages. This is confined to a session that is already unreadable.

## D4. A new key prefix, `nexusops:session:v2:{id}`; legacy keys are never touched

**Decision.** New sessions live at `nexusops:session:v2:{id}`. The legacy record is a hash at
`nexusops:session:{id}`, with fields `absexp=-1`, `sldexp=18000000000` (ticks) and `data` (UTF-8 JSON),
and `InstanceName` is empty (E2). The new version never reads, writes or deletes a legacy record.

**Rationale.**
- A legacy id reads empty at the v2 key, so it is **Missing**, and a fresh session is minted (US3,
  FR-008). No legacy-reading code exists at all.
- No read ever touches a legacy key, so its window is never restarted, and it ages out in at most
  30 min.
- Session ids are validated GUIDs (`AgentService.IsWellFormed`), so `v2:` can never collide with a
  legacy id.

**Rollback and side-by-side versions.** E3 shows what the old binary does with a list stored at its own
key: both its `Get` and its `Set` throw `WRONGTYPE`. The store swallows that, so the session degrades
but never 5xxs. Worse, its failed `Set` still restarts the TTL (E3b). With a new prefix the key spaces
are disjoint:
- a rollback restarts each active conversation once;
- while old and new instances serve side by side, a conversation restarts each time its requests switch
  version: once if routing keeps it on one version, and at every switch if its requests alternate;
- no request fails or logs a store fault in either direction, because neither version reads the other's
  keys.

*Corrected after implementation (analyze I2): the side-by-side bullet said versions "can fork a
conversation once" and that "nothing degrades repeatedly". That holds only when routing is sticky.*

**Alternatives considered.**
- **Reuse the key and map `WRONGTYPE` to Missing, with or without a DEL.** Rejected:
  - FR-008 then hangs on a DEL landing; an abandoned DEL repeats the failure;
  - a rollback leaves the old binary stuck on list keys whose windows its own failed writes keep
    alive;
  - side-by-side instances degrade on each other's keys.

## D5. The bound is a per-call `WaitAsync`, never retried; the abandoned task is observed

**Decision.**
- Every store call is awaited as `call.WaitAsync(bound, cancellationToken)`, which is
  `DailyTokenBudget.cs:141`'s pattern with the bound taken from configuration (D7).
- A read passes the request's token. A save passes `CancellationToken.None`, unchanged (`AgentService.cs:185`,
  002 FR-005).
- Nothing is retried (FR-005).
- A small shared helper wraps the call. On expiry it attaches
  `ContinueWith(t => _ = t.Exception, OnlyOnFaulted | ExecuteSynchronously)` to the abandoned task, so a
  late fault is observed.
- StackExchange.Redis's own `AsyncTimeout` (5000 ms) is left alone.

**Rationale.**
- **Abandoned commands land at most once** (E4):
  - a command abandoned at 250 ms during a pause completed once after unpause;
  - a command SE.Redis itself reported as timed out still executed on resume;
  - a command issued while disconnected sat in the backlog
    (`BacklogPolicy.QueueWhileDisconnected=true`) and executed once on reconnect.

  So an expired save usually still lands, never twice. Atomic appends make a late landing harmless,
  with the pair intact. This is the property the spec's "write that times out but lands later" edge
  case relies on. It is also why a timed-out save's log entry means "outcome unknown", not "lost".
- `TimeProvider` buys nothing here. E6: a `TimeProvider` subclass passed to `WaitAsync` still timed out
  on a real timer, and `NexusOps.Tests/ManualTimeProvider.cs` overrides only `GetUtcNow`. The tests are
  deterministic by outcome instead (D6):
  - a store that never answers, with a 50 ms bound, always expires;
  - a store that answers at once, under a 30 s bound, never does.
- `AsyncTimeout` is shared with the tally. Lowering it would make the other callers fail sooner for no
  gain, and a command it times out still lands (E4). The bound is the contract, and `AsyncTimeout` stays
  the backstop that eventually frees the abandoned task.
- *Added after implementation (checklist CHK011): `AsyncTimeout` also caps the bound in practice. During
  a stall it fails a command after about 5 s (E4(b): 5009 ms), so a bound above about 5000 adds little,
  and the call still ends as a `timeout`. The user chose to document this ceiling rather than change the
  range (spec Clarifications, 2026-12-09).*
- `DailyTokenBudget` drops its abandoned task unobserved. That is invisible rather than harmful on
  .NET, but the session store observes its own.

**Alternatives considered.**
- **Lowering `AsyncTimeout` on the shared multiplexer.** Rejected, for the reasons above.
- **A virtual-time `ITimer` fake.** Rejected: it adds machinery the outcome-deterministic tests do not
  need.

## D6. Test seam: a narrow `ISessionListStore`, with a gated in-memory double

**Decision.** A narrow public interface sits under `RedisConversationStore`. It is public like every
other AgentHost type: the repo has no `InternalsVisibleTo`, and the tests use only public types.

```csharp
public interface ISessionListStore
{
    Task AppendAsync(string key, IReadOnlyList<string> elements, int maxElements, TimeSpan ttl); // D2 script
    Task<IReadOnlyList<string>> ReadAsync(string key);                                          // LRANGE 0 -1
    Task RefreshAsync(string key, TimeSpan ttl);                                                // EXPIRE
    Task DeleteAsync(string key);                                                               // DEL
}
```

- `RedisSessionListStore` is the **only** code that touches `IDatabase`.
- `RedisConversationStore` keeps everything else, all of it testable offline:
  - JSON;
  - the v2 key;
  - the bound;
  - classification;
  - logging;
  - the mapping to `HistoryResult`.
- The test double, `InMemorySessionListStore`, has a lock-guarded dictionary of lists with the same
  atomic semantics and a visible per-key TTL. It also has:
  - per-call gates (`TaskCompletionSource`), so a test can hold two saves open and release them in a
    chosen order (SC-001, 100 rounds);
  - a never-answer mode (US2);
  - a throw mode (D8 classification);
  - `SeedRaw`, for unreadable elements and for legacy keys at the old prefix (US3, FR-008).

**Rationale.**
- `NexusOps.Tests` has no mocking library, and `IDatabase` has hundreds of members.
- With the seam, FR-010's offline tests cover every behaviour except the Redis commands themselves.

**Not covered offline.** These are left to FR-011's live drill (`drill.sh race|cap|unreadable`) and to
E5's transcripts:
- the Lua script;
- LTRIM boundaries against real Redis;
- the real `WRONGTYPE` exception shape.

**Alternatives considered.**
- **Faking `IDatabase` by hand, or adding Moq/NSubstitute.** Rejected: a new dependency, and brittle
  against the `ScriptEvaluateAsync` overloads.
- **An `IDistributedCache` fake.** Rejected: it cannot express an atomic append.
- **A Redis-backed test in `NexusOps.IntegrationTests`.** Deferred, not rejected. Its fixture removes
  `redis` from the topology today, and a store-level container test is a larger change than this
  feature needs.

## D7. The bound's setting: `Session:StoreTimeoutMilliseconds`

**Decision.** `ConversationSessionOptions` gains:

```csharp
[Range(1, 60000, ErrorMessage = "Session:StoreTimeoutMilliseconds must be an integer between 1 and 60000.")]
public int StoreTimeoutMilliseconds { get; set; } = 1000;
```

Registration is unchanged: `.Bind(...).ValidateDataAnnotations().ValidateOnStart()`, at
`Program.cs:49-52`. The env-var form is `Session__StoreTimeoutMilliseconds`.

**Rationale.**
- An int in milliseconds matches its neighbours (`MaxTurns`, `SlidingExpirationMinutes`, and 018's
  `PerCallerWindowSeconds`).
- A `TimeSpan` would be a trap. E6: `TimeSpan.Parse("1")` is **one day**.
- The upper limit stops a typo from effectively disabling the bound.
- FR-006's three invalid cases fail with two exception types, and both name the key (E7):
  - non-numeric values (`"abc"`, `"1.5"`) fail at **binding**, with `InvalidOperationException: Failed
    to convert configuration value 'abc' at 'Session:StoreTimeoutMilliseconds'…`;
  - zero and negative values fail validation, with `OptionsValidationException` naming the key.

  So the tests assert on the message, not on a single exception type.
- The 1 s default comes from the clarification.

## D8. Degraded-log classification and cancellation

**Decision.** `session.degraded` keeps its event name, its fields, `SessionLogToken`, and its four
category **values**. Their sources change:

| Category | Source after this feature | Read outcome |
|---|---|---|
| `timeout` | the bound expired (`TimeoutException`), or SE.Redis's own `RedisTimeoutException` | Unavailable |
| `serialisation` | unreadable stored data: `JsonException`, or `RedisServerException` `WRONGTYPE` | **Missing** (FR-008) |
| `configuration` | auth/ACL faults: `RedisConnectionException` with `FailureType == AuthenticationFailure`, or a `RedisServerException` starting `NOAUTH`, `WRONGPASS` or `NOPERM` | Unavailable |
| `connection` | everything else | Unavailable |

A read whose **request token** is cancelled rethrows `OperationCanceledException`, so it is neither
logged nor reported as Unavailable:

```csharp
catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
```

**Rationale.**
- FR-009 requires these four causes to be distinguishable. Keeping the existing values spares anyone
  querying the logs; `serialisation` already meant unreadable data.
- `configuration` loses its old source with `IDistributedCache`: `DistributedCacheEntryOptions`
  rejected a non-positive window, and startup validation already prevents that. Auth/ACL faults are the
  misconfiguration a Redis-direct store can actually hit.
- **Cancellation.** Today a client disconnect during the read is swallowed and logged as `timeout`, so
  Redis is blamed for something it did not do. The turn then runs with an already-cancelled token, the
  model call throws at once, and the budget is charged an estimate for a call that was never made.
  Propagating takes the path that already exists for a disconnect during the model call
  (`AgentService.cs:54-63` rethrows; `ChatEndpoints` does not catch it, and ASP.NET Core treats it as an
  aborted request). The only visible changes are a disconnected client freeing its concurrency slot at
  once, the bogus log disappearing, and the bogus charge disappearing.
- Nothing is saved for a turn whose caller disconnected before the model answered, as today. The spec's
  edge case was corrected to say so.

**Alternatives considered.**
- **Renaming `serialisation` to `unreadable-data`.** Rejected: churn for log consumers with no
  behavioural gain.
- **A new `cancelled` category.** Rejected: a disconnect is not a store fault, so it does not belong in
  `session.degraded` at all.

## D9. Element encoding, the cap, and today's message shapes

**Decision.**
- **Encoding.** One JSON string per message, serialising the unchanged `ConversationTurn(Role, Content,
  Timestamp)` with `JsonSerializerDefaults.Web`, the store's existing options.
- **Saves are unchanged in shape.**
  - The success path appends `[user, assistant]` in one script call.
  - The model-failure path appends `[user]`.
  - So adjacent user messages can occur, exactly as today.
- **The cap.** LTRIM counts messages. An odd cap, or a user-only save, can leave a history that starts
  with an assistant message, as today.
- **No empty session.** An empty session can no longer exist. `AppendTurnsAsync(id, [])` creates
  nothing, because RPUSH with no values is skipped: the store returns early for an empty list.
  Production never appends an empty list (`AgentService.cs:74/:79`). The test
  `GetHistory_ForAnEmptyButExistingSession_ReportsFoundNotMissing` pinned the old format, so it is
  replaced (SC-006).
- **Delete.** `DeleteSessionAsync` deletes the v2 key only, bounded and best-effort, as today. It has
  no production caller.

## D10. Live verification (FR-011): a deterministic race, plus stall, busy, legacy, unreadable and cap checks

**Decision.** The drill is `quickstart.md`'s runbook. Its script, `drill.sh`, is copied into this
folder from the orchestration lane. The method is pause-overlap:
1. Two chats on one session are in flight.
2. `docker pause` the Aspire Redis **while both model calls run**.
3. Both saves queue.
4. `docker unpause`.

With today's code, both saves' GETs are in the socket before either SET can be sent, so the later SET
replaces the earlier one. E8 ran this against the **real current `RedisConversationStore`**, and turn B
was lost, with no error and no log. With the D2 script both pairs survive (E5).

The drill has a **before** run on today's code and an **after** run, plus:
- the stall timing (REL-10);
- an 11-chat busy check against the concurrency ceiling;
- planted legacy, unreadable and near-cap sessions.

**Rationale.**
- REL-2's natural race window is the milliseconds between GET and SET inside one save. The pause turns
  it into the whole pause.

## D11. Observability: no new meter

**Decision.** No meter or counter is added. The existing structured `session.degraded` warning (D8)
covers every bound expiry, and `AddRedisClient` keeps the StackExchange.Redis tracing instrumentation.

**Rationale.**
- The spec asks for logs (FR-009).
- Principle VI is met by ServiceDefaults plus these logs.
- A counter, like 018's, is cheap to add later, if operators need to alert on store stalls.

## D12. Documentation scope (FR-012)

**Decision.** This feature updates the following:
- **README.md**: the session text, and the testing paragraph that cites "a fake `IDistributedCache`".
- **CLAUDE.md**:
  - the Tech Stack row "Session Store | Redis via `IDistributedCache`";
  - Configuration: the new key;
  - Current Build State: a feature 021 entry;
  - the Session Management bullet's "20-turn cap" wording, which the cap counts in messages.
- **Live code comments**:
  - `RedisTokenTallyStore.cs:10`, which names `AddRedisDistributedCache`;
  - `ConversationSessionOptions.SlidingExpirationMinutes`'s remark about `DistributedCacheEntryOptions`;
  - the classification comment in `RedisConversationStore`.

ISSUES.md REL-2 and REL-10 are flipped to fixed **in the follow-up branch after merge**, as SEC-3 was:
#155 did not touch ISSUES.md, and #156 did. Historical `specs/` are never edited.

## Evidence

Scratch programs lived in the orchestration lane's `_handoff/021-research-scratch/{reg,probe,race}/`,
outside the repo. The transcripts are trimmed.

**E1: registrations**, `AddRedisDistributedCache` and `AddRedisClient` in all four combinations:
```
cache:         IConnectionMultiplexer regs=1  health: StackExchange.Redis[]  distinct=1  IDistributedCache=RedisCacheImpl
cache+client:  IConnectionMultiplexer regs=2  health: StackExchange.Redis[]  distinct=2  IDistributedCache=RedisCacheImpl
client:        IConnectionMultiplexer regs=1  health: StackExchange.Redis[]  distinct=1  IDistributedCache=none
client+cache:  IConnectionMultiplexer regs=2  distinct=2
InstanceName=''
```

**E2: the legacy format**, real `RedisCache` over the same multiplexer:
```
legacy type=Hash ttl=00:29:59.99
  absexp = -1 ; sldexp = 18000000000 ; data = <bytes>
ttl after Get (was set to 100s)=00:29:59.99      # a read restarts the sliding window today
```

**E3: MULTI against Lua on a hash key, and the old binary against a list key:**
```
tx committed=True; rpush -> WRONGTYPE; ltrim -> WRONGTYPE; expire ok
  ttl after tx=00:29:59 (was ~100s)                 # EXPIRE ran despite the failures
lua -> RedisServerException: WRONGTYPE ... on @user_script:1
  ttl after lua=00:01:39                            # unchanged: the script aborted
old Get on list -> WRONGTYPE ; old Set on list -> WRONGTYPE
E3b: ttl after old Get only=00:01:39 ; ttl after old Set only=00:29:59   # a failed old Set refreshes the TTL
```

**E4: abandoned calls**, with `docker pause`/`unpause` and `stop`/`run`:
```
AsyncTimeout=5000ms, BacklogPolicy abort-on-fail=False queue-while-disconnected=True
(a) caller gave up at 254ms; after unpause: RanToCompletion; INCR count on server: 1     # landed once
(b) RedisTimeoutException at 5009ms; after unpause the timed-out INCR still landed
(c) stopped -> INCR issued, caller gave up at 250ms; new server on same port -> backlog task ran; counter = 1
```

**E5: the Lua save against real Redis:**
```
paused overlap:                 base-u, base-a, A-u, A-a, B-u, B-a
100 rounds, 2 concurrent saves: bad=0
cap 6 after 15 pair-saves:      u12,a12,u13,a13,u14,a14  ttl=00:29:59
read of a missing key -> empty; v2 read of an id that exists only at the legacy prefix -> 0 elements, legacy hash untouched
```

**E6: `TimeProvider` and `TimeSpan`:**
```
Task.WaitAsync(50ms, TimeProvider subclass with no overrides) -> TimeoutException on a real timer
TimeSpan.Parse("1") = 1.00:00:00
```

**E7: option binding**, an `int` with `[Range]` under `.Bind().ValidateDataAnnotations().ValidateOnStart()`:
```
[abc]  InvalidOperationException: Failed to convert configuration value 'abc' at 'Session:StoreTimeoutMilliseconds' to type 'System.Int32'.
[1.5]  InvalidOperationException: (same shape)
[0]    OptionsValidationException: ... 'Session:StoreTimeoutMilliseconds must be between 1 and 60000.'
[-5]   OptionsValidationException: (same)
[1000] -> 1000
```

**E8: the race against today's code.** The real `RedisConversationStore` and `RedisCache`, with two
`AppendTurnsAsync` calls queued behind `docker pause` and an `unpause` after 1.5 s:
```
PRE-FIX: base-u, base-a, A-u, A-a        # turn B lost: no error, no log
```
