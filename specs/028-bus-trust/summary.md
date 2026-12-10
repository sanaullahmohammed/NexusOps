# Feature 028 summary: trust between services and the message bus

**Closes** ISSUES.md SEC-6 (bus messages trusted on one shared credential). **Branch** `028-bus-trust`, on
master `50f3666`. **Date** 2026-12-10.

## What changed

- **One identity per bus participant.** `agent-host`, `workflow-orchestrator`, `order-service`,
  `inventory-service`, `product-service` and `notification-service` each connect as a RabbitMQ user of
  their own. Each user has no tag and one generated, least-privilege permission entry. The AppHost
  generates and persists each password as a secret parameter, so local setup has no new step. Each
  service still reads `ConnectionStrings:rabbitmq`, and no service references the admin connection any
  more.
- **One publisher per message type.**
  - `agent-host` alone may publish the five human-authority messages: requests and decisions.
  - `workflow-orchestrator` alone may publish the execution and compensation commands, the restock
    command, `notification-requested` and all internal saga traffic.
  - The domain services publish nothing; they only reply, and only to the orchestrator's reply address.
  - No participant can read, bind to, delete or reconfigure another participant's queues or exchanges.
- **One declaration.** The declaration lives in `NexusOps.Contracts/Bus/`. The rights and the RabbitMQ
  definitions document are generated from it by `NexusOps.Messaging`. Offline tests fail if the
  declaration misses a message type, gives one two publishers, or disagrees with what a host registers.
- **Failure visibility.**
  - Saga replies are bounded (`BusReplies:SendTimeoutSeconds`, default 5 s). A reply that can't be
    delivered is dropped and logged as `bus.reply_dropped`, without identities.
  - AgentHost's five bus requests are bounded too, send included (T042a, below).
  - Every connection is named after its participant.

## Live drill (FR-019): same AppHost volumes, before on `50f3666`, after on the integrated branch

Logs: `_handoff/028-drill/before-drill.log` and `_handoff/028-drill/after-drill.log`.

| Step | Before (shared `guest` credential) | After (per-participant users) |
|---|---|---|
| 1. Forged `ApproveOrderAction` for alice's pending ORD-0006 refund, as order-service, decider carol | Accepted. Saga `Completed`, decider carol; ORD-0006 refunded 199.99 | `403 ACCESS_REFUSED` (write to `…:ApproveOrderAction`, user `order-service`). Still `AwaitingApproval`, no decider; ORD-0006 untouched |
| 2. Forged `ExecuteOrderMutation` (refund ORD-0004, 25.00), as agent-host | Accepted. ORD-0004 refunded 25.00, no saga row | `403` (write to `…:ExecuteOrderMutation`, user `agent-host`). ORD-0004 `shipped` |
| 3. Forged `CompensateOrderMutation` (ORD-0004 to Delivered), as order-service | Accepted. ORD-0004 back to `delivered` | `403`. Unchanged |
| 4. Tap `ApproveOrderAction` with a private queue, as order-service | Accepted | `403` "read access to exchange '…:ApproveOrderAction'", using a queue order-service may own (step 4b) |
| 5. Default exchange, routing key `ExecuteOrderMutation` (refund ORD-0005), as order-service | Accepted. ORD-0005 refunded 10.00, no saga row | `403` "write access to exchange 'amq.default'". Untouched |
| 6. bob approves alice's step-1 refund through `/approve` | Already executed by the forgery | `Executed`. Row: requester alice, decider bob |
| 7. Connections | 7, all `guest` | One per participant, each its own user and named after it. The one `guest` connection is Aspire's health check |
| 8. Broker log | 0 `access_refused` | One `access_refused` per attempt, naming the user, operation and resource |
| 9. The refund alice left pending before the switch, approved by bob after it | n/a | `Executed` (FR-010) |

After the drill, every service's console output, the AppHost log and the drill log held no credential,
no credentialed `amqp://` and no token. Caller names appear only in the drill script's own narration
("bob approves …"); identity values are printed as yes/no flags.

## Tests (T046, main worktree)

| Suite | Before (master) | After |
|---|---|---|
| `NexusOps.Tests` (offline, CI on every PR) | 418 | **530/530** (112 new) |
| `NexusOps.IntegrationTests` (Docker, CI on push to master) | 5 | **26/26** (21 new: 15 refusal cases, 6 users connecting). The 5 existing flows pass under the new users |
| Evaluation dataset `--validate-only` | pass | pass |
| notification-service `tsc --noEmit` | pass | pass |

The security sweep (T045, `_handoff/028-impl/sweep.md`) passed:
- no credential in any tracked or new file;
- `NexusOps.Contracts/Messages`, migrations, `NexusOps.ServiceDefaults`, `appsettings*.json` and health
  wiring all unchanged;
- no participant has `.*`.

## F0's verdict (T001), in short

All six questions came back Yes on a scratch AppHost:
- `WithContainerFiles` resolves the generated passwords;
- the broker imports the definitions and passes Aspire's health check;
- a restart re-applies the definitions;
- host processes connect through the DCP proxy;
- a volume created before 028 accepts the definitions, and its old admin keeps working;
- the AppHost wiring can be tested offline on a bare builder.

The `WithBindMount` fallback was not needed. Full evidence: `_handoff/028-f0/verdict.md`, summarized in
research.md D6.

## Deviations from the plan

1. **T042a added: AgentHost's bus requests are bounded, send included.** MassTransit's request timeout
   starts only once the send completes, and a refused send retries until a cancellation token fires.
   The first full integration run hung for 3 hours on T030's "not silent" case. The broker log showed
   order-service's refused declare repeated every ~30 s while the test's 5 s request timeout never
   fired. AgentHost's `/approve`, `/reject` and three bus tools passed only the caller's own token, so
   under a misconfiguration a caller would have waited until they gave up (FR-013). A new
   `GetBoundedResponse` bounds the whole request by the request's own timeout. It throws the same
   `RequestTimeoutException`, so every response and message is unchanged. The CI helper script now runs
   the integration tests with `--blame-hang-timeout 10m`.
2. **`WithBusIdentity` adds only the reference**, not `WaitFor`, because `WaitFor` doesn't compile on
   `IResourceBuilder<IResourceWithEnvironment>` (F0). Each project keeps its own `.WaitFor(rabbitmq)`. No
   offline test checks the wait.
3. **The admin user comes from `UserNameReference`** (`guest`), because `UserNameParameter` is null by default
   (F0). research.md D6 and data-model.md were corrected.
4. **The sagas' `.Respond(...)` activities are bounded too** (lane C). They answer `AlreadyDecided` and
   `NotFound`. Plan D8 listed only the `RespondAsync` and stored-address sends, but these activities
   reach the same caller-named address.
5. **Three AgentHost request clients are minted per call** through `IClientFactory`, so DI never sees them.
   The registration-match test names them in an explicit list and fails on any disagreement with the
   declaration (lane A).
6. **The integration tests share one collection fixture.** The existing class moved from `IClassFixture` to
   `[Collection]`, so the new classes don't boot a second topology. The fixture gives each run fresh
   in-memory bus passwords, so tests never write the developer's AppHost user secrets (lane B).
7. **Drill script fixes during the after half.**
   - Step 4 first used a server-named queue, which order-service may not declare. So the refusal came at
     `queue.declare`, before the bind was tried. Step 4b re-ran it with a queue order-service may own,
     and the bind was refused on read access, which is what the step means to show.
   - Step 7's parser expected a `longstr` tag that this broker version doesn't print, so the before log's
     "(none)" connection names are unreliable. Its users (all `guest`) are correct.
   - Both are fixed in the drill scripts.
8. **Cost:** `NexusOps.Tests` now references `NexusOps.AppHost` for the offline wiring test, so CI's
   restore pulls about 310 MB of DCP and dashboard packages.
9. **A process side effect, not a code change.** Each AppHost run rewrote `frontend/package-lock.json`
   with npm noise (13+/30−). It was restored after each run and is not part of this change.

## Residual risk (research D1)

- **The agent host is trusted to state identities.** Separation of duties now holds against every
  participant except a compromised AgentHost, or a leak of AgentHost's broker credential. Either can
  still submit requests and decisions in any caller's name.
- **Disruption, not forgery.** A participant can disrupt flows it takes part in: it can delete or
  reconfigure the routes it publishes or consumes. Each domain service also has configure rights on the
  orchestrator's reply names, which RabbitMQ requires for the reply exchange MassTransit declares. None
  of these lets anyone forge a message.
- **Out of scope:**
  - the domain services' anonymous HTTP reads (new SEC-8);
  - broker network isolation and TLS;
  - `CompensateOrderMutation` accepting any target status (linked to REL-5).

  These go on the post-merge register branch (`_handoff/028-register-followup.md`).
