# Feature 021: live verification record (T002, T033, T034, T036)

**Date:** 2026-12-09.

**Topology:** `dotnet run --project NexusOps.AppHost` (Aspire 13.6.5) on WSL2, with Docker-provisioned
Redis, RabbitMQ and PostgreSQL. Real Azure AI Foundry settings came from user secrets plus the
`AZURE_AI_FOUNDRY_API_KEY` fallback. No secret values were printed: `drill.sh` runs `redis-cli` inside
the Redis container, with `REDISCLI_AUTH` taken from the container's own environment.

AgentHost was reached through the DCP proxy at `http://localhost:5186`. Its stdout came from DCP's
capture file, copied out before each shutdown. Settings were passed as environment variables exported
in the AppHost's shell:
- `ChatGuardrails__PerCallerPermitLimit=100`, so the drill does not rate-limit itself;
- `ChatGuardrails__MaxConcurrentRequests=3`, for `busy` with `BUSY_N=4`;
- `Session__StoreTimeoutMilliseconds=6000` for the after-race only, and unset (the 1000 ms default)
  everywhere else.

## Before: today's code (`1171afb`, T002)

| Check | Result |
|---|---|
| `race before` | `messages=4 expected=6 lost=2 raced=yes`. Both chats returned `200`, 0.13–0.14 s after the unpause. The history holds the base pair and turn A; **turn B vanished, with no `session.degraded` and no error** (REL-2) |
| `stall before` | healthy baseline 3.13 s. Under pause: 16.02, 12.24 and 11.96 s, all `200`, the session id echoed each time (REL-10: about 10 s per chat) |
| `busy` (`BUSY_N=4`) | `ok=3 busy=1`, slowest 8.96 s. All 3 admitted chats' saves timed out after about 5 s, so those turns were dropped |

Logs: two `session.degraded` per stalled chat, as the quickstart expected. The categories were
`timeout`, `timeout`, then `connection` ×4. After its first timeouts, StackExchange.Redis treated the
connection as failed, so later calls still waited about 5 s each, but surfaced as connection faults.

## After: the integrated feature branch (T034)

| Check | Result |
|---|---|
| `race after` (bound 6000 ms) | `messages=6 expected=6 lost=0 raced=yes`. Both chats finished 0.13 s after the unpause, so both saves had queued behind the pause. Both pairs are intact and adjacent, in completion order (bravo, then alpha). No `session.degraded` |
| `stall after` | healthy baseline 1.73 s. Under pause: 3.81, 3.84 and 3.59 s, all `200`, session id echoed. That is +2.08, +2.11 and +1.86 s, one bound for the read plus one for the save. SC-002 allows two bounds (2 s) with the tally's 250 ms calls on top, so all three pass. The baseline is a single sample, and model latency varies by a few hundred ms between calls |
| `busy` (`BUSY_N=4`) | `ok=3 busy=1`, slowest 3.49 s, against 8.96 s before: 5.47 s lower, past the 4 s pass mark |
| `legacy` | `status=200 newSession=yes`. The legacy hash's TTL went 120 → 118 s, so it was not restarted, and no v2 key was created for the old id |
| `unreadable` | `status=200 newSession=yes`. The TTL went 120 → −2: deleted on encounter |
| `cap` | `status=200 sameSession=yes llen=20`. `seed-0` was dropped, `seed-1` (an assistant message) now leads, and the new pair is last |

**Log checks** (agent-host stdout, attributed by phase timestamps):

| Phase | `session.degraded` |
|---|---|
| stall | 6 × `timeout`: a read and a save for each of 3 chats |
| busy | 3 × `timeout`: the 3 admitted saves (these chats carried no session id, so nothing was read) |
| legacy | none: a legacy id is simply missing |
| unreadable | exactly 1 × `serialisation`, `HistoryLoadedBeforeFailure=True`, `TurnCountLoaded=1` |
| cap | none |
| outside those windows | none. No healthy call was cut off at the default bound (SC-003) |

Every entry carried only the hashed token, and no conversation text appeared in any `session.*` line.

**Abandoned saves landed.** After the stall and busy phases, while Redis was still up:
- the stall session held 10 messages: the setup and baseline pairs, plus all 3 stalled turns, whose saves
  had been logged `timeout` and reported unconfirmed;
- each of the 3 busy sessions held its pair.

This is research E4 seen live. A cut-off save usually still lands, once, with its pair intact, which is
why the spec calls its outcome unknown rather than lost.

## WRONGTYPE at the v2 key (added during verification)

The store lane left one question open. `Classify` and the read path assume real Redis's WRONGTYPE
error text starts with `WRONGTYPE`, and no drill reached that path: `legacy` reads a different key, and
`unreadable` seeds a list. `drill.sh wrongtype` now seeds the v2 key as a string. On a fresh AppHost at
the default bound, it returned `status=200 newSession=yes`, and the key's TTL went 120 → −2 (deleted on
encounter). The log had exactly one `session.degraded serialisation False 0` and no exception. Research
E3 had already shown the Lua save's error starting with `WRONGTYPE`.

## `/health` with Redis paused (T036)

On a fresh AppHost, Redis was paused for 6 s. Three probes during the pause, and one each before and after,
all answered `200 {"status":"healthy"}` in 3–4 ms. A Redis ping to a paused server would have blocked,
so the untagged `StackExchange.Redis` check (research E1) is still outside readiness.

## Startup validation at process start (T033)

| Value | Result |
|---|---|
| `0`, `-1`, `60001` | exit 134, `OptionsValidationException: … 'Session:StoreTimeoutMilliseconds must be an integer between 1 and 60000.'` |
| `abc`, `1.5` | exit 134, `InvalidOperationException: Failed to convert configuration value '<v>' at 'Session:StoreTimeoutMilliseconds' to type 'System.Int32'.` |

## Deviations

- **The first race design missed 3 of 3 attempts on the before-run.**
  - It used tool-calling prompts, a 0.8 s pause start and a 7 s pause. The model took 7–14 s, outlasting
    the pause, so the saves never overlapped and nothing was lost.
  - `drill.sh` now uses one-word, tool-free prompts and a 0.5 s start with a 4.5 s pause. The pause
    stays inside StackExchange.Redis's 5 s `AsyncTimeout` on the old code, so the queued GETs race
    rather than time out.
  - It also prints `raced=yes|no`: both chats must finish within `RACE_SLACK` (1 s) of the unpause.
  - Both recorded races ran with this version, on the first attempt.
- **quickstart.md §2 did not work as written.** Outside the AppHost, AgentHost refuses to start without
  `ConnectionStrings:rabbitmq` (Program.cs:79) before it reaches options validation. The recipe now
  passes placeholder connection strings, which are never contacted.
- **SC-006 note.** `ANonPositiveSlidingExpiration_WouldHaveThrownOnEveryWrite` was retired (T007). It
  pinned `DistributedCacheEntryOptions`, which is no longer on the write path. The validation itself
  stays covered by `ANonPositiveSlidingExpiration_IsRejected`.
  `GetHistory_ForAnEmptyButExistingSession_ReportsFoundNotMissing` was replaced, because an empty
  session can no longer exist (D9). Every other existing test kept its name and assertion.
- **Integration fix.** `DeleteSessionAsync` would have logged a cancelled caller as a `connection` fault.
  It now swallows that cancellation unlogged (FR-009), pinned by `ACancelledDelete_IsNotLogged`.
- **Tests not seen failing first.** The store lane wrote T012 and T019 alongside T009's tests, and landed
  T025 together with T028, because the WRONGTYPE branch needs `Classify`. Those tests were never run
  against missing code.
- **Tests beyond tasks.md.** The store lane added `AnAbandonedCall_ThatFaultsLater_IsObservedAndRaisesNothing`
  and a theory variant of the next-turn test, covering legacy and unreadable data.
- **Two test defects, found by a free-tier code review and fixed.** The review was opencode, read-only,
  with the worktree's fingerprint unchanged before and after.
  - The test double's `ReleaseAppend` left a released append parked, so `ReleaseAll` applied it again.
    Each of the atomicity test's 100 rounds ended with 10 messages instead of 6, after its assertions
    had run. Released appends are now marked and never re-applied, and each round asserts 6 after
    `ReleaseAll`. On the old double, that assertion fails: `Expected: 6, Actual: 10`.
  - `AnAbandonedCall_ThatFaultsLater_IsObservedAndRaisesNothing` asserted nothing, so it passed with or
    without `BoundedStoreCall.Observe`. It now forces finalization and counts
    `TaskScheduler.UnobservedTaskException` events that carry its own marker exception. With both
    `Observe(call)` statements removed, it fails: `Expected: 0, Actual: 1`.
  - The review's two other findings were stale. Its worktree had been synced before the docs, the drill
    and this record existed.
  - After the fixes, the suite is still 312/312, with no test added or removed.

## Test totals

`dotnet test NexusOps.deployable.slnf`: **312/312**. That is 249 cases before the feature, less 2 removed,
plus 65 new. Both totals were counted with `dotnet test NexusOps.Tests --list-tests`, at `1171afb` and on
the branch. The 2 removed are the retired and replaced tests named under Deviations. Every other existing
test kept its name, and no other assertion was removed.

| Test class | Methods | Cases | Change |
|---|---|---|---|
| `Sessions.SessionStoreAtomicityTests` | 5 | 5 | new |
| `Sessions.SessionStoreBoundTests` | 10 | 10 | new |
| `Sessions.SessionStoreLegacyTests` | 8 | 13 | new |
| `Sessions.RedisConversationStoreTests` | 18 | 30 | rewritten over the seam: +18 cases (6 methods), 1 replaced |
| `Sessions.AgentServiceTests` | 23 | 30 | +7 cases (6 methods) |
| `Sessions.SessionConfigurationTests` | 8 | 16 | +9 cases (3 methods), 1 retired |
| `AgentHost.ChatFailureResponseTests` | 3 | 3 | new |

Methods are `[Fact]` and `[Theory]` methods. Cases count each theory row separately, and the 312 total
counts cases.

**Post-merge, not in this branch:** flip ISSUES.md REL-2 and REL-10 to `fixed-in-#NN` (FR-012).
