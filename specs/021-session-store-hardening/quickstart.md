# Quickstart: Session Store Hardening

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md) | **Drill script**: [drill.sh](drill.sh)

## Prerequisites

- .NET 10 SDK and Docker. Node.js 24+ is needed only because the AppHost starts the frontend resources.
- **For the live drill only:**
  - Azure AI settings (user secrets, or the `AzureAI__*` env forms);
  - `python3` and `curl`. There is no `jq` on this machine.
- The drill spends Azure AI tokens: about 25 short chats in all, plus any race reruns.

## 1. Offline verification (no Redis, no network, no credentials)

```bash
dotnet test NexusOps.deployable.slnf
```

Expect 312/312: the 249 from before this feature, less the 2 retired or replaced, plus 65 new
([summary.md](summary.md)). Every store test runs
against `InMemorySessionListStore`, the gated in-memory double behind the `ISessionListStore` seam
([research.md](research.md) D6).

| Test file (`NexusOps.Tests/`) | Covers |
|---|---|
| `Sessions/SessionStoreAtomicityTests.cs` | FR-001, FR-002, FR-003, SC-001: 100 rounds of two overlapping saves released in random order; every message kept, each pair adjacent; the cap enforced in the same step |
| `Sessions/SessionStoreBoundTests.cs` | FR-004, FR-005, US2, SC-002, SC-003. A store that never answers: a read reports Unavailable within the bound, a save returns unconfirmed within the bound, one `session.degraded` `timeout` per call, no second call (no retry). A healthy store under a large bound cuts nothing off. A read or delete cancelled by the request token is not logged, and the read propagates. A call abandoned by the bound that faults later raises no unobserved task exception |
| `Sessions/SessionStoreLegacyTests.cs` | FR-008, US3, SC-004. A legacy key at the old prefix reads Missing. An unreadable v2 element reads Missing, logs `serialisation` once, is never given an EXPIRE and is best-effort deleted. The next turn behaves normally |
| `Sessions/RedisConversationStoreTests.cs` (rewritten over the seam) | SC-006 (the existing behaviour cases), FR-009 (category per failure: `timeout`, `connection`, `configuration`, `serialisation`; hashed token only; no conversation text) |
| `Sessions/SessionConfigurationTests.cs` | FR-006, SC-005: `0`, `-1`, `abc`, `1.5` and `60001` each fail and name `Session:StoreTimeoutMilliseconds`; the default is 1000 |
| `Sessions/AgentServiceTests.cs` | FR-013 and FR-007: `session.history_saved` only after a confirmed save; `AgentInvocationException.PromptRecorded` reflects the failure-path save; a cancelled read charges nothing and saves nothing |
| `AgentHost/ChatFailureResponseTests.cs` | FR-013: the 500 detail with the prompt recorded (today's text) and with the save unconfirmed; status, fields and `sessionId` unchanged |

**Not covered offline:**
- the Lua save script itself;
- `LRANGE`, `EXPIRE` and `LTRIM` against real Redis;
- the real `WRONGTYPE` exception;
- StackExchange.Redis's late landing of abandoned commands.

Section 3 covers them live (FR-011, SC-007). [research.md](research.md) E3 to E5 recorded them against a
spike Redis.

## 2. Startup validation (FR-006, SC-005)

The offline theory in `SessionConfigurationTests` is authoritative. To see the failure at process start:

```bash
cd NexusOps.AgentHost
for v in 0 -1 abc 1.5 60001; do
  echo "--- Session__StoreTimeoutMilliseconds=$v"
  ConnectionStrings__rabbitmq=amqp://guest:guest@127.0.0.1:1/ ConnectionStrings__redis=127.0.0.1:1 \
  Session__StoreTimeoutMilliseconds=$v dotnet run 2>&1 | grep -m1 "Session:StoreTimeoutMilliseconds"
done
```

Outside the AppHost, AgentHost needs connection strings before it gets as far as validation
(`Program.cs` refuses to start without `ConnectionStrings:rabbitmq`). Placeholder values are enough,
because validation fails before anything connects. The Azure AI settings still come from user secrets.

Each value must stop the host with a message naming `Session:StoreTimeoutMilliseconds`, in one of two
shapes:
- `0`, `-1` and `60001` give an `OptionsValidationException`;
- `abc` and `1.5` give a binding `InvalidOperationException`, `Failed to convert configuration value …
  at 'Session:StoreTimeoutMilliseconds'`.

## 3. Live drill (FR-011)

[drill.sh](drill.sh) does the following:
- finds Aspire's Redis container (`redis-*`, or set `REDIS_CONTAINER`);
- runs `redis-cli` **inside** it, with the password read from the container's own `REDIS_PASSWORD`, so
  it never appears on a command line;
- tries `--tls --insecure` first, then plain;
- **always unpauses Redis on exit.**

Each subcommand prints one `DRILL-…-RESULT:` line.

Settings reach `agent-host` as environment variables exported in the shell that runs the AppHost
(confirmed by feature 018's drill, `specs/018-chat-cost-guardrails/summary.md`):

```bash
export ChatGuardrails__PerCallerPermitLimit=100   # the default 10 per 60 s would rate-limit the drill itself
export ChatGuardrails__MaxConcurrentRequests=3    # only for `busy`, run with BUSY_N=4 (3 chats instead of 10)
dotnet run --project NexusOps.AppHost
curl -s localhost:5186/health                     # agent-host through the DCP proxy
```

### 3a. Before: today's code (master `1171afb`)

```bash
D=specs/021-session-store-hardening/drill.sh
$D race before     # expect lost>=1 raced=yes, e.g. "messages=4 expected=6 lost=2 raced=yes"
$D stall before    # expect each chat at about baseline + 10 s (read ~5 s + the old save's GET ~5 s), all 200
BUSY_N=4 $D busy   # record ok/busy and slowest=
```

- `race` is valid only when it prints `raced=yes`, not `race missed, rerun`: both chats must finish within
  `RACE_SLACK` (default 1.0 s) of the unpause, so both saves queued behind the pause. Rerun if needed.
  `PAUSE_AT` (0.5 s) and `PAUSE_FOR` (4.5 s) set the pause. Keep `PAUSE_FOR` under StackExchange.Redis's
  5 s `AsyncTimeout`, or the old code's queued reads time out instead of racing.
- The old store logs two `session.degraded` per stalled chat.

### 3b. After: the feature branch

- **Race.** Restart the AppHost with `export Session__StoreTimeoutMilliseconds=6000`, so the bound does
  not abandon the queued saves mid-pause. The saves land either way (research E4), but the log is
  cleaner. Then:

  ```bash
  $D race after      # expect "messages=6 expected=6 lost=0 raced=yes"
  ```

- **Everything else.** Restart with the variable unset (the 1000 ms default), then:

  ```bash
  $D stall after     # expect each chat within baseline + 2.25 s, all 200, sessionId echoed
  BUSY_N=4 $D busy   # expect ok=3 busy=1, slowest= at least 4 s below the before run's
  $D legacy          # expect status=200 newSession=yes, legacy TTL not extended, ok=yes
  $D unreadable      # expect status=200 newSession=yes, TTL not extended or key deleted (-2), ok=yes
  $D wrongtype       # expect status=200 newSession=yes, key deleted (-2), ok=yes
  $D cap             # expect llen=20, seed-0 dropped (oldestKept=seed-1:yes), ok=yes
  ```

**Pass criteria:**
- race `lost=0 raced=yes`;
- `stall after`: every chat `200` with its `sessionId` echoed, each within baseline + 2 bounds + 250 ms
  (SC-002: one bound for the read, one for the save, and the daily tally's own call on top). At the
  default bound that is baseline + 2.25 s;
- `busy`: no 5xx, each chat either `ok` or refused as `busy`, and `slowest=` at least 4 s below the
  before run's, the client's 5 s timeout having been replaced by the 1 s bound. The admitted chats call
  the model concurrently, so they run slower than the one-chat baseline. A threshold on that baseline
  would measure model latency, not the store;
- `legacy`, `unreadable`, `wrongtype` and `cap` all `ok=yes`;
- no `session.degraded` outside the `stall`, `busy`, `unreadable` and `wrongtype` phases (SC-003: at the
  default bound, no healthy call is cut off).

The daily tally's own 250 ms calls also degrade during a pause, and that is expected (feature 018).

**Log checks on the after run** (agent-host stdout):
- `unreadable`: exactly one `session.degraded` with category `serialisation` for that session's hashed
  token, and no conversation text;
- `stall after`: `session.degraded … timeout` entries, with the hashed token only;
- `legacy`: no `session.degraded` for that id. A legacy id is simply missing;
- `wrongtype`: exactly one `session.degraded … serialisation False 0`, since nothing was loaded.

### Logs

DCP writes each resource's stdout to `/tmp/aspire-dcp*/<guid>_out`, and **deletes the files when the
AppHost stops**. Copy them out first:

```bash
mkdir -p /tmp/claude-drill/before && cp /tmp/aspire-dcp*/*_out /tmp/claude-drill/before/
grep -l "session\." /tmp/claude-drill/before/*_out            # find agent-host's file
grep -h "session\.\|chat_guardrail" /tmp/claude-drill/before/*_out | head -50
```

Do the same into `/tmp/claude-drill/after/`. Quote only the relevant lines in the record. They carry
hashed tokens only by design, but check before sharing.

### Cleanup

```bash
git checkout -- frontend/package-lock.json   # the AppHost's webfrontend-installer rewrites it
git status --short                           # nothing else may be modified
```

### Record

Write the before and after `RESULT` lines, the stall times and the key log lines into this feature's
`summary.md`, as 018 did. Note any deviations: missed races, or 429s counted as `rate_limited` rather
than `busy`.
