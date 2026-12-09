---

description: "Task list for feature 021, session store hardening"
---

# Tasks: Session Store Hardening

**Input**: Design documents from `/specs/021-session-store-hardening/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md), [data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. FR-010, SC-006 and SC-007 demand automated tests that need no Redis, network or
credentials. Within each story, write the tests first and expect them to fail (a compile failure
counts) before the implementation lands.

**Organization**: Grouped by user story (spec.md). The D-numbers refer to [research.md](research.md).
The store's own source file, `RedisConversationStore.cs`, is rewritten in US1 and extended in US2, US3
and US4, so those store tasks run in order. Everything else is marked [P] where its files are disjoint.

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: the user story the task belongs to (US1–US4)

---

## Phase 1: Setup

- [X] T001 Baseline on `1171afb`: `dotnet test NexusOps.deployable.slnf` is 249/249 (the orchestration
  tests lane recorded it before any change).
- [X] T002 Run the live **before** drill (quickstart.md §3a) on today's code, before any code change from
  this feature reaches the main worktree:
  - export `ChatGuardrails__PerCallerPermitLimit=100` and `ChatGuardrails__MaxConcurrentRequests=3`, with
    `Session__StoreTimeoutMilliseconds` unset;
  - run `drill.sh race before` (rerun while it prints `race missed`), `drill.sh stall before`, and
    `BUSY_N=4 drill.sh busy`;
  - copy agent-host's DCP stdout file before the AppHost stops, and keep the `DRILL-…-RESULT:` lines for
    `summary.md` (T035).

  **Done 2026-12-09 on `1171afb`.**
  - `race before`: `messages=4 expected=6 lost=2 raced=yes`, with no `session.degraded` in the race
    window. The loss was silent.
  - `stall before`: a 3.1 s healthy baseline, then 16.0, 12.2 and 12.0 s, all `200`, with the session id
    echoed. Two entries per chat: `timeout`, then `connection` once StackExchange.Redis gave up on the
    connection.
  - `busy`: `ok=3 busy=1`, slowest 9.0 s. All 3 admitted saves timed out, so those turns were dropped.
  - The first race design missed 3/3: tool-calling prompts kept the model busy 7–14 s, past the 7 s
    pause. `drill.sh` now uses one-word prompts and checks that both chats finished within 1 s of the
    unpause.

---

## Phase 2: Foundational (blocks every story)

These changes are small and behaviour-neutral. Apply them once, then copy the same diff into every
implementation worktree, so the lanes start from one base.

- [X] T003 In `NexusOps.AgentHost/Services/IConversationStore.cs`, make
  `AppendTurnsAsync(string sessionId, IReadOnlyList<ConversationTurn> newTurns, ConversationSessionOptions options, CancellationToken cancellationToken = default)`
  return `Task<bool>`. Its XML doc says:
  - `true` when the store confirmed the save, or there was nothing to append;
  - `false` when the save failed or its time bound expired. The outcome is then unknown, and the save may
    still land later (research D5);
  - it never throws (FR-013, data-model.md "Save outcome mapping").
- [X] T004 In `NexusOps.AgentHost/Services/RedisConversationStore.cs`, adapt the existing
  `AppendTurnsAsync` to compile:
  - `return true;` after `SetStringAsync`;
  - `return false;` at the end of the `catch`.

  No other change. US1 replaces this file.
- [X] T005 [P] In `NexusOps.Tests/Sessions/Doubles.cs`, make `FakeConversationStore.AppendTurnsAsync`
  return `Task<bool>`:
  - add `public bool ConfirmSaves { get; set; } = true;`;
  - return `false` when `IsUnavailable` or `!ConfirmSaves`. In both cases the write is dropped, and
    `AppendedTo` is still recorded;
  - otherwise return `true`.
- [X] T006 [P] In `NexusOps.AgentHost/Configuration/ConversationSessionOptions.cs`, add the setting
  exactly as research D7 gives it:

  ```csharp
  [Range(1, 60000, ErrorMessage = "Session:StoreTimeoutMilliseconds must be an integer between 1 and 60000.")]
  public int StoreTimeoutMilliseconds { get; set; } = 1000;
  ```

  - Its XML doc summarises contracts/session-store-settings.md: per call, never retried, and the headroom
    guidance.
  - Rewrite `SlidingExpirationMinutes`'s `<remarks>`, which cite `DistributedCacheEntryOptions` (D12). A
    non-positive window would make every save's `EXPIRE` delete the session at once. Startup validation
    refuses it.
  - Change `MaxTurns`'s summary to "Maximum number of stored messages (user and assistant each count
    one)", keeping the `[Range]` and its message (D9).
- [X] T007 [P] In `NexusOps.Tests/Sessions/SessionConfigurationTests.cs`, delete
  `ANonPositiveSlidingExpiration_WouldHaveThrownOnEveryWrite`.
  - It pins `DistributedCacheEntryOptions`, which leaves the write path.
  - `ANonPositiveSlidingExpiration_IsRejected` keeps covering the validation itself.
- [X] T008 [P] Create `NexusOps.AgentHost/Services/ISessionListStore.cs`, the public seam of research D6.

  ```csharp
  public interface ISessionListStore
  {
      Task AppendAsync(string key, IReadOnlyList<string> elements, int maxElements, TimeSpan ttl);
      Task<IReadOnlyList<string>> ReadAsync(string key);
      Task RefreshAsync(string key, TimeSpan ttl);
      Task DeleteAsync(string key);
  }
  ```

  XML docs:
  - `AppendAsync` appends `elements` in order, trims the list to its newest `maxElements`, and sets its
    expiry to `ttl`, **as one atomic step** with respect to every other caller (FR-001 to FR-003).
  - `ReadAsync` returns every element, oldest first. An empty result means the key is absent: the store
    never holds an empty list.
  - No method takes a token. The caller bounds and abandons calls (D5).

**Checkpoint:** `dotnet build NexusOps.deployable.slnf` succeeds, and `dotnet test` gives 248/248 (T007
removed one test).

---

## Phase 3: User Story 1 — Concurrent turns on one conversation are never lost (P1) 🎯 MVP

**Goal**: one atomic append per save on a v2 list key, so overlapping saves keep every message, each pair
adjacent, with the cap and the window applied in the same step (FR-001 to FR-003, D2, D4, D9).

**Independent test**: `SessionStoreAtomicityTests` against `InMemorySessionListStore`, plus the live
`drill.sh race after` (T034).

### Tests (write first, expect failure)

- [X] T009 [P] [US1] Create `NexusOps.Tests/Sessions/InMemorySessionListStore.cs`, the D6 double
  implementing `ISessionListStore`. A single lock guards everything.

  State:
  - `Dictionary<string, List<string>>` for the lists and `Dictionary<string, TimeSpan>` for each key's TTL.
  - `AppendAsync` appends, trims to the newest `maxElements` and sets the TTL in one locked step. An empty
    `elements` is a no-op.
  - `ReadAsync` returns a copy, or an empty list.
  - `RefreshAsync` sets the TTL only if the key exists.
  - `DeleteAsync` removes the list and its TTL.

  Inspection:
  - `ElementsOf(key)`, `TtlOf(key)` (`TimeSpan?`), `Exists(key)`;
  - `SeedRaw(string key, TimeSpan? ttl, params string[] elements)`, which writes raw elements: unreadable
    ones, or a legacy key;
  - `Calls`, an ordered list of `(SessionListOp Op, string Key)`, recorded on entry of every call;
  - `CallCount(SessionListOp op)`.

  Controls, with `public enum SessionListOp { Append, Read, Refresh, Delete }`:
  - `FailOn(op, Exception ex)`: every call of that op returns a faulted task.
  - `HangOn(op)`: every call of that op returns a task that never completes, and is kept so that
    `FaultHung(Exception ex)` can fault it later.
  - `HoldAppends()`: later appends park without being applied. `PendingAppends` is their count, and
    `WaitForPendingAppendsAsync(int n)` waits until `n` are parked. `ReleaseAppend(int ordinal)` applies
    the `ordinal`-th parked append, counted in arrival order from 0, atomically, then completes its task.
    `ReleaseAll()` applies the rest in arrival order.
- [X] T010 [P] [US1] Create `NexusOps.Tests/Sessions/SessionStoreAtomicityTests.cs`.

  Setup: a `RedisConversationStore` over the T009 double, with
  `Options.Create(new ConversationSessionOptions { StoreTimeoutMilliseconds = 30000 })`. The large bound
  keeps the bound from firing while appends are held.

  Tests:
  - `OverlappingSaves_KeepEveryMessage_AcrossOneHundredRounds` (SC-001, FR-001, FR-002). For 100 rounds,
    each on a new GUID session:
    1. Save a base exchange.
    2. Call `HoldAppends()`.
    3. Start two saves, `[uA, aA]` and `[uB, aB]`, without awaiting them.
    4. `WaitForPendingAppendsAsync(2)`.
    5. Release the two in an order drawn from `new Random(21)`, then await both. Each returns `true`.
    6. Read: Found, 6 messages. The base pair comes first, and each turn's pair is adjacent and in order
       (user, then assistant).
  - `OneSave_IsExactlyOneAppend` (FR-001). A save makes exactly one `Append` call and no `Read` or
    `Delete` call: there is no read-modify-write.
  - `OverlappingSaves_PastTheCap_KeepTheNewestMessages_OldestFirstDropped` (US1 scenario 3, FR-003). With
    `MaxTurns = 4`, seed 4 messages, then hold and release two pair-saves. Exactly 4 messages remain: the
    two pairs, in release order.
  - `AUserOnlySave_IsStoredAlone_AndLeavesAConcurrentPairIntact` (US1 scenario 4).
  - `ASave_SetsTheWindow_InTheSameCall` (FR-003). The single `Append` call carried `MaxTurns` and
    `TimeSpan.FromMinutes(SlidingExpirationMinutes)`, and `TtlOf(key)` equals the window.
- [X] T011 [P] [US1] Rewrite `NexusOps.Tests/Sessions/RedisConversationStoreTests.cs` over the T009 double
  (SC-006).
  - Keep every existing test name and its behavioural assertion.
  - Replace `CreateCache()`/`MemoryDistributedCache` with `new InMemorySessionListStore()`.
  - Replace the `ThrowingCache` class with `FailOn(...)` for every op.
  - Construct the store with `Options.Create(new ConversationSessionOptions { StoreTimeoutMilliseconds = 30000 })`.

  Replace `GetHistory_ForAnEmptyButExistingSession_ReportsFoundNotMissing`, which pinned the old format,
  with `AppendingNothing_CreatesNoSession_AndReportsConfirmed` (D9):
  - `AppendTurnsAsync(id, [])` returns `true`;
  - no `Append` call is made;
  - the next read is Missing.

  Add:
  - `Keys_UseTheV2Prefix`. The only key written is `nexusops:session:v2:{id}`.
  - `EachMessage_IsOneWebJsonElement`. The element is `{"role":"user","content":…,"timestamp":…}`,
    camelCase as in data-model.md, and deserialises back to an equal `ConversationTurn`.
  - `AFoundRead_RestartsTheWindow`. After a Found read, one `Refresh` was issued with the window: today's
    sliding semantics (D3).

### Implementation

- [X] T012 [US1] Create `NexusOps.AgentHost/Services/RedisSessionListStore.cs`,
  `public sealed class RedisSessionListStore(IConnectionMultiplexer redis) : ISessionListStore`. This is
  the only code that touches `IDatabase`. Follow `Guardrails/RedisTokenTallyStore.cs` for
  `redis.GetDatabase()` and `ScriptEvaluateAsync`.
  - `AppendAsync`:
    - return at once if `elements` is empty, because `RPUSH` needs a value;
    - otherwise `ScriptEvaluateAsync(SaveScript, [key], [maxElements, (long)ttl.TotalSeconds, ..elements])`,
      where `SaveScript` is the Lua from contracts/session-storage-and-logs.md, verbatim, as a `const string`.
  - `ReadAsync`: `ListRangeAsync(key, 0, -1)`, mapped to `string[]`.
  - `RefreshAsync`: `KeyExpireAsync(key, ttl)`.
  - `DeleteAsync`: `KeyDeleteAsync(key)`.
  - The XML doc cites D2: a script, not MULTI, because EXPIRE must not run after a failed RPUSH.
- [X] T013 [US1] Rewrite `NexusOps.AgentHost/Services/RedisConversationStore.cs` over the seam, with
  constructor
  `(ISessionListStore store, IOptions<ConversationSessionOptions> options, ILogger<RedisConversationStore> logger)`.
  - Key: `nexusops:session:v2:{sessionId}` (D4).
  - Each element is `JsonSerializer.Serialize(turn, JsonOptions)`, with `JsonSerializerDefaults.Web`
    (D9).
  - `AppendTurnsAsync`:
    - an empty `newTurns` returns `true`;
    - otherwise make **one** `AppendAsync(key, elements, options.MaxTurns, TimeSpan.FromMinutes(options.SlidingExpirationMinutes))`,
      using the `options` argument;
    - return `true` on success, or log `session.degraded` and return `false` on any exception.
  - `GetHistoryAsync`:
    - `ReadAsync`. An empty result is `HistoryResult.Missing()`.
    - Deserialise every element. If all succeed, make a best-effort `RefreshAsync(key, window)` using the
      injected options, ignore any failure without a log, and return `Found`.
    - A failure to parse is logged `serialisation` and reported `Unavailable` for now. US3 turns it into
      Missing.
    - Any other exception: log and return `Unavailable`, as today.
  - `DeleteSessionAsync`: `DeleteAsync(key)`, logged on failure, as today.
  - Keep `LogDegraded`'s message template and fields exactly:
    `session.degraded {SessionIdPrefix} {ErrorCategory} {HistoryLoadedBeforeFailure} {TurnCountLoaded} {Timestamp}`.
- [X] T014 [US1] Wire the store:
  - In `NexusOps.AgentHost/NexusOps.AgentHost.csproj`, replace `Aspire.StackExchange.Redis.DistributedCaching`
    13.6.5 with `Aspire.StackExchange.Redis` 13.6.5.
  - In `NexusOps.AgentHost/Program.cs`, replace `builder.AddRedisDistributedCache("redis");` with
    `builder.AddRedisClient("redis");`, and comment why (D1: one shared multiplexer for the store and the
    tally, and the same untagged health check).
  - Register `builder.Services.AddSingleton<ISessionListStore, RedisSessionListStore>();` before the
    `IConversationStore` registration.
  - Confirm that `AgentServicesStartupTests` still pass.
- [X] T015 [US1] Remove the `Microsoft.Extensions.Caching.Memory` reference from
  `NexusOps.Tests/NexusOps.Tests.csproj`, after checking that nothing in `NexusOps.Tests` references
  `MemoryDistributedCache`, `IDistributedCache` or `DistributedCacheEntryOptions` (`grep -rn`).

**Checkpoint:** T010 and T011 pass, along with every earlier test.

---

## Phase 4: User Story 2 — A stalled store costs each chat a bounded, short delay (P1)

**Goal**: every store call is bounded by `Session:StoreTimeoutMilliseconds` and never retried. A cancelled
read propagates without a log. The failure-path 500 stops claiming a save it cannot confirm (FR-004,
FR-005, FR-013, D5, D8's cancellation rule).

**Independent test**: `SessionStoreBoundTests`, the FR-013 cases in `AgentServiceTests`, and
`ChatFailureResponseTests`.

### Tests (write first, expect failure)

- [X] T016 [P] [US2] Create `NexusOps.Tests/Sessions/SessionStoreBoundTests.cs`.

  Setup:
  - The store sits over the T009 double, with `StoreTimeoutMilliseconds = 50` and the logger from a
    `CapturingLoggerProvider` (`NexusOps.Tests/AgentHost/ChatGuardrails/CapturingLoggerProvider.cs`).
  - Every await on the test side is wrapped in `.WaitAsync(TimeSpan.FromSeconds(10))`, so a missing bound
    fails rather than hangs.

  Tests:
  - `AReadThatNeverAnswers_ReportsUnavailable_WithinTheBound` (US2 scenario 1, FR-004). The result is
    Unavailable, it takes under 3 s, and there is exactly one `session.degraded` with category `timeout`.
  - `ASaveThatNeverAnswers_ReturnsUnconfirmed_WithinTheBound` (US2 scenario 2). It returns `false` in
    under 3 s, with one `timeout` entry.
  - `ADeleteThatNeverAnswers_IsBounded_AndLogged` (FR-004).
  - `ACutOffCall_IsNeverRetried` (FR-005). After each of the three cases, `CallCount` for that op is 1.
  - `AFoundRead_WhoseRefreshNeverAnswers_IsStillFound_WithinOneBound` (D3). With `HangOn(Refresh)`, the
    read is Found in under 3 s and nothing is logged.
  - `AHealthyStore_UnderALargeBound_CutsNothingOff` (SC-003). With a 30 s bound, a save, a read and a
    delete all succeed with no entries.
  - `AChatOnAStalledStore_CompletesNormally_KeepingTheCallersId` (US2 independent test, SC-002). Use
    `AgentService` over this store with `FakeAgent.Echoing()` (Doubles.cs), `HangOn` for every op, and a
    seeded caller id. The chat returns the reply and the caller's id in under 3 s, with exactly two
    `timeout` entries (the read and the save).
    - Assert only on `session.degraded` entries: `session.history_saved` gating is US2's T022, which
      may land in another lane.
  - `ACancelledRead_Propagates_AndIsNotLogged` (FR-009's disconnect rule, the "bound and cancellation"
    edge case). With `HangOn(Read)` and a token cancelled after 20 ms, under a 30 s bound,
    `GetHistoryAsync` throws `OperationCanceledException` well before the bound, and nothing is logged.
- [X] T017 [P] [US2] Add the FR-013 and cancellation cases to `NexusOps.Tests/Sessions/AgentServiceTests.cs`.
  - Build the `AgentService` with an `ILogger<AgentService>` from a `CapturingLoggerProvider` wherever a
    case asserts on logs.
  - Add `public bool HonourCancellation { get; set; }` to `FakeConversationStore` in
    `NexusOps.Tests/Sessions/Doubles.cs`. When it is set, `GetHistoryAsync` calls
    `cancellationToken.ThrowIfCancellationRequested()`.

  Cases:
  - `OnSuccess_HistorySavedIsLogged_OnlyWhenTheStoreConfirms`. With `ConfirmSaves = false`, no
    `session.history_saved`. With `true`, exactly one.
  - `WhenTheAgentFails_AndTheSaveIsConfirmed_PromptRecordedIsTrue`.
  - `WhenTheAgentFails_AndTheSaveIsNotConfirmed_PromptRecordedIsFalse` (US2 scenario 5). There is no
    `session.history_saved`, and `SessionId` is unchanged.
  - `WhenTheAgentFails_AndTheStoreIsUnavailable_PromptRecordedIsFalse`.
  - `ACancelledHistoryRead_EndsTheTurn_ChargingAndSavingNothing`:
    - `HonourCancellation = true`, a seeded caller id, a pre-cancelled token and a
      `RecordingDailyTokenBudget`;
    - `SendAsync` throws `OperationCanceledException`;
    - the agent is never invoked, `Charges` is empty, and `AppendedTo` is empty.
- [X] T018 [P] [US2] Create `NexusOps.Tests/AgentHost/ChatFailureResponseTests.cs`, covering FR-013 and
  contracts/chat-failure-response.md. Use `ChatGuardrailTestHost.StartAsync()` and set
  `host.Agent.Throw = new AgentInvocationException(sid, new InvalidOperationException("boom"), promptRecorded: …)`.
  - `WhenThePromptWasRecorded_TheDetailIsUnchanged`. The response is 500 `application/problem+json` with
    title `The agent could not complete the request.`, the contract's recorded `detail` verbatim, and
    `sessionId == sid`.
  - `WhenTheSaveWasNotConfirmed_TheDetailSaysSo`. The same status, title and `sessionId`, with the
    contract's unconfirmed `detail` verbatim. The detail contains neither `was recorded` nor `resend`.
  - `BothVariants_HaveTheSameFields`. The JSON property-name sets of the two bodies are equal.

### Implementation

- [X] T019 [US2] Create `NexusOps.AgentHost/Services/BoundedStoreCall.cs`, an `internal static class`
  (D5).
  - `Task<T> RunAsync<T>(Task<T> call, TimeSpan bound, CancellationToken ct)` and a non-generic
    `Task RunAsync(Task call, TimeSpan bound, CancellationToken ct)`. Each awaits
    `call.WaitAsync(bound, ct)`.
  - On `TimeoutException`, or on `OperationCanceledException` when `ct` is cancelled, attach
    `call.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default)`
    so a late fault is observed, then rethrow.
  - Never retry.
  - The XML doc cites E4: an abandoned command usually still lands, never twice.
- [X] T020 [US2] In `NexusOps.AgentHost/Services/RedisConversationStore.cs`, run every seam call through
  `BoundedStoreCall` with `TimeSpan.FromMilliseconds(StoreTimeoutMilliseconds)`.
  - **Read**: run `ReadAsync` under the request token. Start a `Stopwatch` first. Give the follow-up
    `RefreshAsync` only the **remaining** bound, under `CancellationToken.None`, and skip it when nothing
    remains. Its failure or expiry is swallowed with no log.
  - Add `catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }`
    ahead of the general catch, so a disconnect is neither logged nor reported Unavailable (D8).
  - **Save**: run under the passed token, which `AgentService` sets to `CancellationToken.None`. Expiry
    logs `timeout` and returns `false`. A cancelled save token returns `false` without a log.
  - **Delete**: bounded, logged on failure.
  - Use the `options` argument's bound for saves and the injected options for reads and deletes.
- [X] T021 [P] [US2] In `NexusOps.AgentHost/Services/AgentInvocationException.cs`, add a third
  primary-constructor parameter, `bool promptRecorded`, and expose `public bool PromptRecorded { get; }`.
  The remarks add FR-013: it is `true` only when the store confirmed the user turn's save.
- [X] T022 [US2] In `NexusOps.AgentHost/Services/AgentService.cs` (FR-013):
  - `PersistAsync` returns `Task<bool>`.
  - On the success path, log `session.history_saved` (unchanged template and `TurnCount` computation)
    only when `PersistAsync` returned `true`.
  - On the failure path:
    `var recorded = await PersistAsync(activeSessionId, [userTurn], options); throw new AgentInvocationException(activeSessionId, ex, recorded);`.
  - Reword `PersistAsync`'s remarks: "bounded" now means `Session:StoreTimeoutMilliseconds`.
- [X] T023 [US2] In `NexusOps.AgentHost/Endpoints/ChatEndpoints.cs`, choose the 500's `detail` from
  `ex.PromptRecorded`. Both texts are verbatim from contracts/chat-failure-response.md. The title, status
  and `sessionId` extension are unchanged. Rewrite the comment above it: the confirmed case advises
  against resending, and the unconfirmed case says nothing about resending, because a timed-out save may
  still land.

**Checkpoint:** T016 to T018 pass, along with every earlier test.

---

## Phase 5: User Story 3 — Conversations survive the upgrade (P2)

**Goal**: legacy sessions and unreadable data are treated as expired. They read as Missing, a new id is
minted, a read never restarts their window, and unreadable data is logged once and deleted best-effort
(FR-008, D3, D4).

**Independent test**: `SessionStoreLegacyTests`, plus the live `drill.sh legacy` and `unreadable` (T034).

### Tests (write first, expect failure)

- [X] T024 [P] [US3] Create `NexusOps.Tests/Sessions/SessionStoreLegacyTests.cs`. It uses the T009
  double, a 30 s bound unless stated, and a `CapturingLoggerProvider`.
  - `ALegacySession_ReadsAsMissing_AndIsNeverTouched` (US3 scenario 1, FR-008).
    - `SeedRaw("nexusops:session:{id}", ttl: 2 min, "[{\"role\":\"user\",…}]")`, at the legacy prefix.
    - The read is Missing, and nothing is logged.
    - `Calls` holds no entry for the legacy key, and its TTL is unchanged.
  - `AnUnreadableElement_ReadsAsMissing_AndLogsSerialisationOnce` (US3 scenario 3).
    - Seed the v2 key with a valid user element and `not-json{`.
    - The read is Missing, with exactly one `session.degraded`:
      - category `serialisation`;
      - `HistoryLoadedBeforeFailure = true`, `TurnCountLoaded = 2`;
      - `SessionIdPrefix == SessionLogToken.For(id)`;
      - neither the seeded content nor `not-json` appears in any message or state value.
  - `AnUnreadableSession_IsNeverRefreshed_AndIsDeleted`. After that read there is no `Refresh` on the key,
    exactly one `Delete` on it, and `Exists(key)` is false.
  - `AnUnreadableSession_WhoseDeleteNeverAnswers_IsStillMissing_WithinTheBound`. Use a 50 ms bound and
    `HangOn(Delete)`. The result is Missing in under 3 s, with only the one `serialisation` entry.
  - `ElementsOfTheWrongShape_AreUnreadable`. A theory over `null`, `42`, `{}`, `{"role":"system","content":"x","timestamp":"2026-12-08T00:00:00+00:00"}`
    and `{"role":"user","timestamp":"2026-12-08T00:00:00+00:00"}`, which has no content. Each reads
    Missing with `serialisation`.
  - `AWrongTypeKey_ReadsAsMissing`. `FailOn(Read, new RedisServerException("WRONGTYPE Operation against a key holding the wrong kind of value"))`
    gives Missing, `serialisation` with `HistoryLoadedBeforeFailure = false`, and a best-effort
    `Delete`.
  - `AWrongTypeKey_OnSave_ReturnsUnconfirmed_AndLogsSerialisation`. The same exception through
    `FailOn(Append, …)`.
  - `AfterALegacyOrUnreadableSession_TheNextTurnIsNormal` (US3 scenario 2, SC-004).
    - Use `AgentService` over the real store and this double, with `FakeAgent.Echoing()` and
      `NoOpDailyTokenBudget`.
    - Turn 1 presents a legacy or unreadable id. It returns a **new** id, and its two messages are saved
      under `nexusops:session:v2:{newId}` and never under the old key (FR-008).
    - Turn 2 on the new id is Found with those 2 messages, and nothing is logged.

### Implementation

- [X] T025 [US3] In `NexusOps.AgentHost/Services/RedisConversationStore.cs`, rework the read (D3):
  - An element is **unreadable** if `JsonSerializer.Deserialize<ConversationTurn>` throws `JsonException`
    or returns `null`, or if `Role` is not `"user"` or `"assistant"`, or `Content` is `null`.
  - Unreadable data gives **Missing**:
    - log `serialisation` once, with `HistoryLoadedBeforeFailure: true` and
      `TurnCountLoaded: elements.Count`;
    - issue a best-effort `DeleteAsync` within the remaining bound;
    - **never** call `RefreshAsync`.
  - A `RedisServerException` whose message starts with `WRONGTYPE`:
    - on a read, Missing, `serialisation` (`HistoryLoadedBeforeFailure: false`), and a best-effort
      `DeleteAsync`;
    - on a save, `serialisation` and return `false`.
  - The DEL-versus-in-flight-save race is D3's accepted risk. Mention it in a comment.

**Checkpoint:** T024 passes, along with every earlier test.

---

## Phase 6: User Story 4 — Operators can tune the bound and see when it fires (P3)

**Goal**: an invalid bound stops startup and names the key. `session.degraded` tells a timeout from a
connection fault, a configuration fault and unreadable data (FR-006, FR-009, D7, D8).

**Independent test**: the new `SessionConfigurationTests` cases and the classification cases in
`RedisConversationStoreTests`.

### Tests (write first, expect failure)

- [X] T026 [P] [US4] Add to `NexusOps.Tests/Sessions/SessionConfigurationTests.cs` (FR-006, SC-005):
  - `TheStoreTimeout_DefaultsToOneSecond`, which checks for 1000.
  - `AnInvalidStoreTimeout_PreventsStartup_NamingTheSetting`, a theory over `0`, `-1`, `60001`, `abc` and
    `1.5`.
    - Use `Record.Exception(() => Resolve(("StoreTimeoutMilliseconds", v)).Value)`.
    - Assert the exception is not null, and that `Session:StoreTimeoutMilliseconds` appears in its message
      plus, for an `OptionsValidationException`, its `Failures`.
    - The out-of-range values give `OptionsValidationException`. `abc` and `1.5` give the binder's
      `InvalidOperationException` (D7, E7). Assert on the message, not on one exception type.
  - `AValidStoreTimeout_IsAccepted`, a theory over `1`, `250` and `60000`.
- [X] T027 [P] [US4] Add the FR-009 classification cases to
  `NexusOps.Tests/Sessions/RedisConversationStoreTests.cs`, with a `CapturingLoggerProvider`. Each is a
  read and a save under `FailOn(op, ex)`:

  | Exception | Category |
  |---|---|
  | `new RedisTimeoutException("t", CommandStatus.Sent)` | `timeout` |
  | `new RedisConnectionException(ConnectionFailureType.AuthenticationFailure, "auth")` | `configuration` |
  | `new RedisServerException("NOAUTH Authentication required.")` | `configuration` |
  | `new RedisServerException("WRONGPASS invalid username-password pair")` | `configuration` |
  | `new RedisServerException("NOPERM this user has no permissions")` | `configuration` |
  | `new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down")` | `connection` |
  | `new InvalidOperationException("x")` | `connection` |

  For every case:
  - the read is Unavailable and the save returns `false`;
  - exactly one `session.degraded`, carrying `SessionLogToken.For(id)`;
  - the seeded or saved conversation text appears in no message or state value.

### Implementation

- [X] T028 [US4] In `NexusOps.AgentHost/Services/RedisConversationStore.cs`, replace `LogDegraded`'s
  category switch with a `static string Classify(Exception ex)` following D8's table:
  - `TimeoutException` (which covers `RedisTimeoutException`) gives `timeout`.
  - `JsonException`, or a `RedisServerException` starting with `WRONGTYPE`, gives `serialisation`.
  - A `RedisConnectionException` with `FailureType == ConnectionFailureType.AuthenticationFailure`, or a
    `RedisServerException` starting with `NOAUTH`, `WRONGPASS` or `NOPERM`, gives `configuration`.
  - Anything else gives `connection`.

  Remove the old `ArgumentOutOfRangeException` and type-name `"Timeout"` arms. Rewrite the comment: the
  `configuration` category now means auth/ACL faults (D8).

**Checkpoint:** every test in `NexusOps.Tests/Sessions/` and `NexusOps.Tests/AgentHost/` passes.

---

## Phase 7: Polish & verification

- [X] T029 [P] README.md (FR-012, D12):
  - Add a `### Conversation sessions` subsection between `### 5. Send a query` and
    `### Chat cost guardrails`, in the guardrails section's style:
    - a settings table of `MaxTurns` (20 messages), `SlidingExpirationMinutes` (30) and
      `StoreTimeoutMilliseconds` (1000, 1–60000, per store call), with `Session__<Key>` env forms;
    - notes: overlapping turns are both kept (atomic append), a stalled store costs at most one bound per
      call and is never retried, sessions from before the upgrade start afresh once, and the 500's
      detail when the prompt could not be confirmed as recorded.
  - At line ~328, replace "a fake `IDistributedCache`" with the in-memory session list double.
  - At line ~398, change "20-turn cap" to "20-message cap".
- [X] T030 [P] CLAUDE.md (FR-012, D12):
  - Tech Stack row: "Session Store | Redis via StackExchange.Redis (`AddRedisClient`, Aspire-managed)".
  - Configuration: add `Session:StoreTimeoutMilliseconds`, its default, range and env form, and say a
    non-integer or out-of-range value stops startup.
  - The Session Management bullet: "20-turn cap" becomes "20-message cap".
  - Current Build State: a feature 021 entry with the test total from T032 and the live results from
    T034–T035. It follows the 018 entry's shape, including the non-obvious findings: research E3
    (MULTI's EXPIRE ran after WRONGTYPE), E2 (reads restarted the window, so unreadable sessions never
    aged out), and the honest-500 fix.
  - Do not edit historical `specs/`.
- [X] T031 [P] Fix the stale code comments (D12):
  - `NexusOps.AgentHost/Guardrails/RedisTokenTallyStore.cs:10` names `AddRedisDistributedCache`; it
    becomes `AddRedisClient`.
  - `grep -rn "IDistributedCache\|AddRedisDistributedCache\|DistributedCacheEntryOptions"` over
    `NexusOps.AgentHost` and `NexusOps.Tests` must find nothing.
- [X] T032 Run:
  - `dotnet build NexusOps.deployable.slnf`;
  - `dotnet test NexusOps.deployable.slnf`, and record the total;
  - `dotnet build NexusOps.IntegrationTests`, compile-only, because it builds the AppHost, which
    references AgentHost.

  The session tests must pass with no Redis running, because they are hermetic.
- [X] T033 Check startup validation at process start, per quickstart.md §2. Each of `0 -1 abc 1.5 60001`
  must stop AgentHost, naming `Session:StoreTimeoutMilliseconds`.
- [X] T034 Run the live **after** drill on the integrated branch, per quickstart.md §3b:
  - with `Session__StoreTimeoutMilliseconds=6000`, `drill.sh race after`, which must give
    `messages=6 expected=6 lost=0` and not be missed;
  - at the default bound, `stall after`, `BUSY_N=4 busy`, `legacy`, `unreadable` and `cap`;
  - copy the logs out, make the log checks, and run `git checkout -- frontend/package-lock.json`.
- [X] T035 Write `specs/021-session-store-hardening/summary.md`, as 018's was written. Include:
  - the before and after `RESULT` lines and stall times;
  - the key log lines, which carry hashed tokens only;
  - the test total;
  - any deviations.
- [X] T036 Final review:
  - re-read every changed `.cs` file for TODOs;
  - confirm that `/health` still excludes Redis (the `StackExchange.Redis` check is untagged, E1);
  - confirm that `git status` shows only this feature's files, with `.vscode/` untracked and never staged.

**Post-merge, not in this branch:** in a plain-git `###-` follow-up branch, flip ISSUES.md REL-2 and
REL-10 to `fixed-in-#NN` and fix their echoes (FR-012), as #156 did for SEC-3.

---

## Dependencies & Execution Order

### Phase dependencies

- **Setup (Phase 1)**: T002 runs now, against today's code. It must finish before any implementation diff
  is applied to the main worktree.
- **Foundational (Phase 2)**: T003–T008. They block every story.
- **US1 (Phase 3)**: after Foundational. It is the MVP.
- **US2 (Phase 4)**:
  - its store tasks, T016, T019 and T020, follow US1's T013 in the same file;
  - its FR-013 tasks, T017, T018 and T021–T023, need only Foundational.
- **US3 (Phase 5)**: T025 follows T020 in `RedisConversationStore.cs`. T024 can be written any time after
  T009.
- **US4 (Phase 6)**:
  - T028 follows T025 in the same file;
  - T026 needs only Foundational;
  - T027 follows T011.
- **Polish (Phase 7)**: after every story. T034 and T035 come after the lanes are integrated.

### Story dependencies

- The stories share one store file, so the **store tasks** run in story order: T013, then T020, then T025,
  then T028.
- The **FR-013 and options tasks** (T017, T018, T021–T023, T026) touch none of the store files, and can
  run alongside the whole store sequence.

### Lanes (herdr, one worktree each; workers never commit)

| Lane | Worktree | Tasks | Files owned |
|---|---|---|---|
| Live | main | T002, later T033–T034 | none: it runs drill.sh and the AppHost |
| Store | `impl-021-store` | T009–T016, T019, T020, T024, T025, T027, T028 | `Services/ISessionListStore.cs` (from T008), `RedisSessionListStore.cs`, `BoundedStoreCall.cs`, `RedisConversationStore.cs`, `Program.cs`, both `.csproj` files, `Tests/Sessions/{InMemorySessionListStore,SessionStoreAtomicityTests,SessionStoreBoundTests,SessionStoreLegacyTests,RedisConversationStoreTests}.cs` |
| API | `impl-021-api` | T017, T018, T021–T023, T026 | `AgentInvocationException.cs`, `AgentService.cs`, `ChatEndpoints.cs`, `Tests/Sessions/{AgentServiceTests,Doubles,SessionConfigurationTests}.cs`, `Tests/AgentHost/ChatFailureResponseTests.cs` |
| Docs | main, after integration | T029–T031 | README.md, CLAUDE.md, `RedisTokenTallyStore.cs` comment |

The lanes own disjoint files, so their diffs apply to the main worktree one after the other without
conflict. `CapturingLoggerProvider.cs` and `FakeAgent` are read, never changed.

---

## Parallel Example

```text
# After Foundational, both lanes start at once:
Store lane: T009 → T010, T011 (tests) → T012 → T013 → T014 → T015 → T016 → T019 → T020 → T024 → T025 → T027 → T028
API lane:   T021 → T017, T018, T026 (tests) → T022 → T023

# Within the store lane, once T009 exists, these test files are independent:
T010 SessionStoreAtomicityTests.cs
T011 RedisConversationStoreTests.cs
T016 SessionStoreBoundTests.cs
T024 SessionStoreLegacyTests.cs
```

---

## Implementation Strategy

### MVP first (US1)

1. Setup and Foundational.
2. US1: atomic appends on the v2 key. REL-2 is closed at this point.
3. **Stop and validate:** T010, T011, and the full suite.

### Incremental delivery

1. US1 closes REL-2.
2. US2 closes REL-10 and makes the 500 honest (FR-013).
3. US3 makes the upgrade safe. Ship it **with** US1, because US1's v2 prefix is what makes legacy
   sessions read as Missing.
4. US4 adds operator tuning and log categories.
5. Polish: docs, the live after-drill, and `summary.md`.

US1 and US3 are one deploy unit in practice. US1 alone already ignores legacy keys, through the new
prefix, but reports unreadable v2 data as Unavailable until T025.

---

## Notes

- Tasks marked [P] touch different files and have no dependency on an incomplete task.
- Commit nothing until the user triggers `/conventional-commit`. Workers never commit.
- Never put the Redis password on a command line: use `REDISCLI_AUTH`, as `drill.sh` does.
- Live runs rewrite `frontend/package-lock.json`. Restore it with `git checkout`.
