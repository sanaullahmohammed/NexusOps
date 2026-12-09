# Implementation Plan: Session Store Hardening

**Branch**: `021-session-store-hardening` | **Date**: 2026-12-08 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/021-session-store-hardening/spec.md`

## Summary

This closes ISSUES.md REL-2 (lost update) and REL-10 (unbounded store waits) by rebuilding
`RedisConversationStore` on a Redis list behind a narrow seam. It also makes the agent-failure 500 honest
about whether the prompt was saved (FR-013).

1. **Atomic save.** One Lua script does RPUSH of the turn's messages, LTRIM to the newest `MaxTurns`,
   and EXPIRE of the window ([research.md](research.md) D2).
2. **Read.** LRANGE, then a parse in C#, then a best-effort EXPIRE only when every element parsed. If
   any element is unreadable, or the key has the wrong type, the read reports **Missing**, logs
   `serialisation`, sends a best-effort DEL, and never restarts the window (D3, FR-008).
3. **New key prefix** `nexusops:session:v2:{id}`. Legacy hashes are never touched and age out (D4).
4. **Bound.** Every store call is a `WaitAsync(Session:StoreTimeoutMilliseconds, ct)`, default 1000. It
   is never retried, and the abandoned task is observed (D5, D7). A read and its follow-up EXPIRE or DEL
   share one bound.
5. **Connection.** `AddRedisClient("redis")` replaces `AddRedisDistributedCache`, so the store shares
   the tally's `IConnectionMultiplexer` (D1).
6. **Classification.** `timeout`, `connection`, `configuration` (auth/ACL) and `serialisation`. A read
   cancelled by the request token propagates and is not logged (D8).
7. **FR-013.** `AppendTurnsAsync` returns whether the store confirmed the save. `session.history_saved`
   is logged only for a confirmed save. `AgentInvocationException.PromptRecorded` chooses the 500's
   detail text ([contracts/chat-failure-response.md](contracts/chat-failure-response.md)).

## Technical Context

**Language/Version**: C# / .NET 10; Lua (one Redis script); Markdown; bash (the drill).

**Primary Dependencies**:
- `Aspire.StackExchange.Redis` 13.6.5 **replaces** `Aspire.StackExchange.Redis.DistributedCaching`
  13.6.5. It was already transitive, so no new transitive packages arrive.
- StackExchange.Redis 2.13.x, unchanged.
- The test project drops `Microsoft.Extensions.Caching.Memory` once no test uses it.

**Storage**: Redis. One list per session at `nexusops:session:v2:{id}`, holding JSON `ConversationTurn`
elements, capped at `MaxTurns` messages, with a TTL of `SlidingExpirationMinutes`
([data-model.md](data-model.md)).

**Testing**: xUnit in `NexusOps.Tests`.
- `InMemorySessionListStore`: atomic semantics, `TaskCompletionSource` gates, never-answer and throw
  modes, raw seeding, a visible TTL.
- The 018 loopback host (`ChatGuardrailTestHost`) and `CapturingLoggerProvider`, which copies state at
  log time.
- No Redis, network or credentials (FR-010).
- The live drill: [quickstart.md](quickstart.md) and [drill.sh](drill.sh).

**Target Platform**: Linux containers and dev hosts; GitHub runners for CI.

**Project Type**: The existing multi-project .NET solution. This changes `NexusOps.AgentHost` and
`NexusOps.Tests`, plus docs.

**Performance Goals**:
- Healthy path: a save is one round trip, against today's read-then-write. A read is LRANGE plus
  EXPIRE, two round trips as today.
- Stall: at most one bound per store call, so at most 2 s per chat at the default, against about 10 s
  today. The tally's own 250 ms calls are separate.

**Constraints**:
- FR-007's contract is frozen, apart from the two 002 clauses it deliberately supersedes and FR-013's new
  500 detail text for an unconfirmed save. The response's shape is unchanged.
- No retries; no 5xx from the store; logs never carry text.
- `IConversationStore` changes inside AgentHost only (no HTTP change): `AppendTurnsAsync` returns `Task<bool>`.

**Scale/Scope**: At most 20 elements per session by default, and one or two elements per save.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

- [x] **I. Cognition/Durability boundary.** The store remains AgentHost's conversation cache. No saga or
  workflow logic is added, and nothing touches WorkflowOrchestrator.
- [x] **II. Curated tool boundaries.** N/A: no new tool or domain capability.
- [x] **III. Approval-gated side effects.** N/A: session history is a conversation cache, not real-world
  state.
- [x] **IV. Message-driven service integration.** N/A: no saga-to-service change.
- [x] **V. Domain pluggability.** The store is domain-agnostic, and no e-commerce knowledge enters
  AgentHost. Open tension 5 is neither improved nor worsened.
- [x] **VI. Observability first.** No new service. `AddRedisClient` keeps the same untagged
  `StackExchange.Redis` health check, so `/health` still excludes Redis, and it keeps the same tracing.
  The `session.*` structured logs are retained (D1, D11).

The Tech Stack table is untouched. "Redis via `IDistributedCache`" is CLAUDE.md's wording, not a
constitutional constraint, and is updated as a docs echo (D12). The branch follows `###-short-name`.

**Post-design re-check (after Phase 1):** all six gates still pass. The design adds a seam and two classes
inside AgentHost, a documented settings key, and one changed 500 detail text.
None of these crosses a boundary. Complexity Tracking stays empty.

## Project Structure

### Documentation (this feature)

```text
specs/021-session-store-hardening/
├── spec.md, checklists/requirements.md
├── plan.md                 # this file
├── research.md             # Phase 0: D1–D12, evidence E1–E8
├── data-model.md           # Phase 1
├── quickstart.md           # Phase 1: offline map + live drill runbook
├── drill.sh                # Phase 1: FR-011 live drill
├── contracts/
│   ├── session-store-settings.md
│   ├── session-storage-and-logs.md
│   └── chat-failure-response.md
└── tasks.md                # Phase 2 (/speckit-tasks)
```

### Source Code (repository root)

```text
NexusOps.AgentHost/
├── NexusOps.AgentHost.csproj            # package swap (D1)
├── Program.cs                           # AddRedisClient("redis"); register ISessionListStore → RedisSessionListStore
├── Configuration/ConversationSessionOptions.cs   # + StoreTimeoutMilliseconds (D7); SlidingExpiration remark reworded
├── Endpoints/ChatEndpoints.cs           # FR-013: detail text chosen by PromptRecorded
├── Guardrails/RedisTokenTallyStore.cs   # doc comment only (it names AddRedisDistributedCache)
└── Services/
    ├── IConversationStore.cs            # AppendTurnsAsync → Task<bool> (confirmed)
    ├── AgentInvocationException.cs      # + PromptRecorded
    ├── AgentService.cs                  # history_saved only when confirmed; passes PromptRecorded
    ├── ISessionListStore.cs             # NEW seam (D6)
    ├── RedisSessionListStore.cs         # NEW: the only IDatabase user (script, LRANGE, EXPIRE, DEL)
    ├── BoundedStoreCall.cs              # NEW: WaitAsync(bound, ct) + observe the abandoned task (D5)
    └── RedisConversationStore.cs        # rewritten over the seam: v2 key, JSON, bound, classification, outcomes
NexusOps.Tests/
├── NexusOps.Tests.csproj                # drop Microsoft.Extensions.Caching.Memory
├── AgentHost/ChatFailureResponseTests.cs        # NEW (FR-013, loopback host)
└── Sessions/
    ├── InMemorySessionListStore.cs      # NEW gated double
    ├── Doubles.cs                       # FakeConversationStore returns a configurable confirmation
    ├── RedisConversationStoreTests.cs   # rewritten over the seam (SC-006, FR-009, cancelled read)
    ├── SessionStoreAtomicityTests.cs    # NEW (SC-001, FR-001..003)
    ├── SessionStoreBoundTests.cs        # NEW (FR-004/005, US2, SC-002/003)
    ├── SessionStoreLegacyTests.cs       # NEW (FR-008, US3, SC-004)
    ├── SessionConfigurationTests.cs     # + StoreTimeoutMilliseconds theory; drop the DistributedCacheEntryOptions test
    └── AgentServiceTests.cs             # + FR-013, cancelled read charges and saves nothing
```

**Structure Decision**: Everything stays inside the existing `NexusOps.AgentHost/Services` and
`NexusOps.Tests/Sessions` layout, and no project is added.

**Accessibility.** The seam and its two implementations are `public`, like every other AgentHost type.
The repo has no `InternalsVisibleTo`, and the tests use only public types, so none is added.

## Design notes

- **The read's bound.** Start a timestamp, and wait LRANGE for `WaitAsync(bound)`. On success, parse.
  Then give the EXPIRE (readable) or the DEL (unreadable) only the **remaining** bound, and ignore its
  expiry. This way the data already read is never thrown away because the follow-up stalled.
- **Saves stay off the request token.** They use `CancellationToken.None` (002 FR-005, unchanged). Their
  outcome is returned, never thrown.
- **`HistoryLoadedBeforeFailure` and `TurnCountLoaded`** keep their places in `session.degraded`, with
  the meanings defined in [contracts/session-storage-and-logs.md](contracts/session-storage-and-logs.md).

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on |
|---|---|---|
| Foundation | `IConversationStore` returns `Task<bool>`; `FakeConversationStore` updated; the package swap and `AddRedisClient` | none |
| A. Store [P] | seam, `RedisSessionListStore`, `BoundedStoreCall`, `RedisConversationStore` rewrite, and its tests (atomicity, bound, legacy, rewritten store tests) | Foundation |
| B. Options [P] | `StoreTimeoutMilliseconds` and its configuration tests | none |
| C. FR-013 [P] | `AgentInvocationException`, `AgentService`, `ChatEndpoints`, and their tests | Foundation |
| D. Docs [P] | README, CLAUDE.md (Tech Stack row, Configuration, Current Build State, the "20-turn" wording), code comments (D12) | A–C final |
| E. Live drill | **before** run: any time, on today's code. **after** run: once A–C are integrated (FR-011) | A–C |

tasks.md supersedes this split. The package swap and `AddRedisClient` moved into US1 (T014), and
`StoreTimeoutMilliseconds` into the foundational phase (T006). Its Lanes table records the lanes that ran.

## Complexity Tracking

None. No constitution gate is violated.
