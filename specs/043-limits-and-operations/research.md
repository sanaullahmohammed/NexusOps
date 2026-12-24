# Research: Limits and Operations

**Source.** The code at `0817813`, and trials on 2026-12-24 with temporary Redis containers and a stand-in for the model. The trial programs used the
unchanged classes of AgentHost and the Aspire version of the repository. They are in `NexusOps.worktrees/_handoff/043-plan-checks/`. The containers and
their volume are removed.

**How each fact is marked.**
- **[run]**: seen in a trial, with its name.
- **[code]**: read from the code.
- **[design]**: a decision not exercised yet.

## Current state [code]

| Point | Today |
|---|---|
| the daily count | one Redis hash per day, one field per process; nothing per caller |
| a failed chat | `500`; no log line, no metric, health unchanged |
| timeouts | eight constants in five files of two services |
| two accepted issuers at once | possible through `ValidIssuers`; the spec said that it is not, and is corrected |
| the approval gate | compares issuer and subject; another issuer always counts as another person |

## D1. The share is a second count with the same script *(FR-001 to FR-008)*

**Decision.** Each charge is written to the hash of the day and to a hash of the day and the caller, in two calls sent together under the present limit of
250 ms. At the start of a chat both are checked, the shared budget first. `ChatGuardrails:PerCallerDailyTokenLimit` is the share; without it, it is half
of `DailyTokenLimit`, at least 1.

**Why.**
- The script already makes repeated writes harmless, and one hash per caller stays small: one field per process.
- One field per caller in the present hash, as the register proposed, would need a sum over all callers at each write, and the previous version would
  read the callers' fields as more use of the budget (FR-024).
- Two calls and not one, because the two keys can be on different nodes of a cluster.

**The two calls give one result.** If one of them fails, the count is degraded once, and it is recovered when both work. The two checks at the start of a chat are also sent
together, so that they cost one limit and not two.

**A chat in progress is not stopped,** and several chats of one caller can start before the first is charged. Both are as with the shared budget.

## D2. An instance puts its counts back after a loss *(FR-006, FR-021)* [design]

The script returns the value that it found. If it is lower than what the store had confirmed when the write was sent, the store has lost data. A later confirmation does not count, because two charges can overlap. The instance then writes
its own count for each caller seen today, not only for the present one. It does the same when the store is back after an outage. No chat waits for this: it
runs in the background. The shared count needs
nothing new: it is one field, and each write carries the full number.

## D3. The count was lost because Redis is killed, up to a minute after its last save *(FR-020)*

**Evidence [run] R1.** Aspire starts Redis as `/bin/sh -c "redis-server … --save 60 1"`. The shell is the container's first process and does not hand the
stop signal on. So after 10 seconds Docker kills everything (exit code 137, 12 s in total), and Redis never saves. It loses what was written since the last
snapshot, up to 60 seconds. This fits the loss that was seen once, about 17,000 tokens.

| Setting | Written just before an orderly stop | After a sudden kill | Existing data at the first start |
|---|---|---|---|
| today, a snapshot after 60 s | **lost** | up to 60 s lost | kept |
| **a snapshot after 1 s** | kept | 1.0 to 1.1 s lost, in 3 of 3 | kept |
| append-only file | kept | not tried | **all of it gone** |

**Decision.** `.WithPersistence(TimeSpan.FromSeconds(1), 1)`, one line in `AppHost.cs`. The 10 seconds before the kill are more than enough for it, so
the fault in the stopping does no harm. Redis takes a snapshot only if something has changed.

**Rejected.** *The append-only file:* switched on by an argument over an existing volume, Redis 8.6 started empty: all four test values were gone.
*Replacing the start command, so that the signal arrives:* it would copy Aspire's own line, with its certificates, and break at an update.

**The number for FR-020:** at most 2 seconds after a sudden end. The conversations in the same Redis gain the same.

## D4. The connection is made in the background, and the start is quiet *(FR-019)*

**Evidence [run] R2,** the first write of a fresh process, with the unchanged classes:

| Machine | First write | Second | First, after one write at the start |
|---|---|---|---|
| quiet | 12–13 ms | under 1 ms | 1 ms |
| 66 busy processes on 22 processors | 28–104 ms | 6–29 ms | 2–16 ms |
| 8 busy processes on one processor | 44–94 ms | 12–15 ms | 10–22 ms |

The warning needs 250 ms and **did not come back in the trial**. But the first write costs ten times a later one, most of it the first run of the code, and
the real start has ten programs starting at once. A write before the first chat takes this away.

**Evidence [run] R3,** Redis not reachable when the service starts:

| Redis | First use of the connection blocks for | The write after it |
|---|---|---|
| nobody listens | 5.1 s | gives up after 0.28 s |
| accepts and stays silent | 15.1 s | gives up after 0.27 s |

The first chat makes this connection today, so it waits that long. The limit of 250 ms does not cover it.

**Decision.**
- `RedisConnection` makes the connection on another thread. Both stores await it under their present limits, so a chat waits at most 1.25
  seconds before its first call to the model (the count and the conversation) and as long again after it, as in any other outage.
- `TallyWarmUp` starts it when the service starts, and then writes 0 to the count, with a limit of 5 seconds after the connection. The host does not wait
  for it.
- A failed write before the warm-up has ended is not logged. If the warm-up itself fails, the warning is logged then, once. So a store that is really down
  is reported even without a chat, which today it is not.

**Rejected.** *A longer limit for the first call:* the first chat would pay for it. *A lower level before the first success:* it hides a real outage.

## D5. What each model failure looks like *(FR-009 to FR-011, FR-014)*

**Evidence [run] M1,** the real client of `AddAgentServices` against a stand-in:

| The model … | Tries | What the caller of the agent sees | Quotes the prompt | Kind |
|---|---|---|---|---|
| refuses with 400, 401 or 404 | 1 | `ClientResultException` with the status | **yes** | `refused` |
| refuses with 429, 500 or 503 | 4 | the same | **yes** | `refused` |
| 400 with code `content_filter` or `context_length_exceeded` | 1 | the same; the code can be read | **yes** | `prompt_refused` |
| breaks off during the answer | 4 | `AggregateException` with `IOException` | no | `broken_off` |
| closes the connection without an answer | 4 | `AggregateException` with status 0 and `IOException` | no | `broken_off` |
| nobody listens, or the name is unknown | 4 | `AggregateException` with status 0 and `ConnectionError` or `NameResolutionError` | no | `unreachable` |
| answers with something that is not JSON, or with nothing | 1 | `JsonReaderException` | no | `failed` |
| **answers 200 with status `failed`** | 1 | **no error: an empty answer** | – | `failed` |
| answers 200, cut short by a content filter | 1 | the text so far | – | none |
| speaks no TLS at a secure address **[design]** | 4 | as above, with `SecureConnectionError` | no | `unreachable` |
| the caller hangs up | – | `TaskCanceledException` | no | none |

**Decision.** `ModelWatchingChatClient` sits directly around the model's client, below the tool loop and the marking. It classes the exception, sets the
state and throws `ModelCallException(kind, status)`. `AgentService` logs and counts it, because it knows the conversation. So a failure of a tool or of Redis
is never taken for one of the model.

- **The provider's own text is never logged.** In six of the cases it quotes the prompt. The status and the kind are enough: README.md says what to do
  for each.
- **`prompt_refused` is logged and counted, but does not change the health.** Otherwise one caller's prompt could make the service look broken.
- **A `failed` answer becomes the same `500` as other failures.** This is the only change to what a caller gets. Today it looks like an answer with no text.
- The client's four tries stay as they are.

## D6. One call to the model ends after 45 seconds *(FR-009, FR-028)*

**Evidence [run] M2.** With a model that accepts the call and never answers, the agent gave up only after **400 seconds**: four tries of 100. Callers hang up long before that: the evaluation
after 60 seconds. A caller who hangs up is not a model failure, so **this outage would never be logged**, and each such chat holds one of the ten places.

**Decision.** `AzureAI:CallTimeoutSeconds`, 45 by default, from 5 to 600, for one call with all its tries. It ends as `no_answer`. The longest whole chat
in 115 measured cases of feature 037 took 8.6 seconds, and it is below the 60 seconds of the evaluation.

- The client waits as long as the provider asks before it tries again. If the time runs out then, the reason is the refusal, for example 429, not silence. A small policy
  in the client's pipeline notes the last status, and the failure is `refused` with it. **[run] M3:** with a limit of 3 seconds, a 429 that asked for 60 seconds ended
  as `refused 429` after 3.0 s, silence as `no_answer` after 3.0 s, both also at the same moment, and a caller who hung up stayed a cancellation.
- **This can end a call that would succeed today** after more than 45 seconds, for example with `ReasoningEffort` `High`. README.md says so beside both settings.

**Rejected.** *Counting callers who hang up after a long wait:* it guesses, and depends on each caller's patience. *The client's own limit per try:* it is
multiplied by the four tries.

## D7. The health answer *(FR-012, FR-013)*

**Decision.** A health check with the tag `ready` reads the state. It answers `Degraded` if the last call failed less than 5 minutes ago. ASP.NET Core answers 200 for it, so
the service stays ready. If the check itself throws, its failure status is `Degraded` too.

- **5 minutes,** because without chats nobody knows more, and an old failure must not count forever. While chats keep failing, each one renews it. The log
  still says once that the model works again when the next call succeeds.
- Each AgentHost process knows only its own calls.
- ASP.NET Core logs a warning at each request of a degraded health, with the check's name and its own text only.

**Rejected.** *An endpoint of its own:* the dashboard and Kubernetes would not ask it. *A test call to the provider:* the user decided against it.

## D8. Two groups of settings, checked where they are used *(FR-015 to FR-018)*

**Decision.** `StepTimeouts` holds the three values of the orchestrator's steps and is given to both services. `RequestTimeouts` holds the five waits of AgentHost. The keys, ranges
and relations are in contracts/settings-and-signals.md.

- **The AppHost needs no change.** Its environment is inherited by every service, as `EvaluationFixtures__Enabled` already uses **[code]**. The live check
  confirms it.
- **The relations use one run without repeats.** The longest execution with the message's four repeats is 75.85 s, but
  `OrderAction:ExecutionTimeoutSeconds` may be 30 today. A stricter check would stop such an installation (FR-024). README.md gives the advice instead. Repeats happen only when
  the message itself fails, for example because the broker is away.
- `StepTimeoutOptions` is a plain class in `NexusOps.Contracts`, because it is an agreement between two services.

**Rejected.** *One value in a message:* it needs a new right on the bus and couples the start of the services.

## D9. The approval gate compares the issuer first *(FR-022, FR-023)*

**Decision.** `OrderActionApprovalRule` gets a third reason, `other_provider`, before the check for the own request. The outcome
`RequesterFromAnotherProvider` is appended with the number 7. The list uses the same rule, so list and gate cannot disagree.

- `409`, as for a missing requester: in both cases nobody can approve it, and the way out is the same.
- **AgentHost goes first in a rollout.** An older one answers `200` with the number 7 in it, which looks like a success at first sight, although nothing was executed.
- A changed subject claim keeps the issuer. No check can see it, so the procedure covers it.

## Open for the implementation

- Whether the AppHost's environment reaches both services for a new section (live check, step 4).
- How often the warning came at a cold start before the change (live check, step 6).
