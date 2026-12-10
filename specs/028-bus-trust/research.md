# Research: Trust Between Services and the Message Bus (028)

**Source.** This file condenses the design spike `bus028` (claude-opus-5-5, high; against master
`50f3666`, 2026-12-10), whose full report is
`NexusOps.worktrees/_handoff/028-bus-trust-spike.md`. It also condenses its scratch experiments E1–E8,
in `_handoff/028-bus-trust-spike-scratch/transcripts/`. The spike ran MassTransit 8.5.12 against
`rabbitmq:4.3-management`, the image tag `Aspire.Hosting.RabbitMQ` 13.6.5 uses. The orchestrator
re-checked the decisive claims against the code and transcripts before `/speckit-specify`.

The spec's Clarifications fixed five decisions (D1, D2, D11, and the out-of-scope items in D12). The
rest are plan-level, below.

## Current state (spike Q1)

- `AppHost.cs:6` adds one RabbitMQ resource with no user parameters. Aspire creates user `guest`,
  tagged `administrator`, with permissions `.* .* .*` on vhost `/` and a generated password. Every
  `WithReference(rabbitmq)` (`AppHost.cs:17,22,27,32,44,54`) injects the same
  `ConnectionStrings__rabbitmq`.
- MassTransit's default topology: one fanout exchange per message type, named `Namespace:Type`
  (`NexusOps.Contracts.Messages:ApproveOrderAction`), except `NotificationRequested`, pinned by
  `[EntityName("notification-requested")]`.
  - Each receive endpoint gets a queue and a same-named exchange, plus `_error` and `_skipped` pairs.
    Each type exchange it consumes is bound to the endpoint exchange (exchange-to-exchange).
  - Every process has one temporary bus endpoint, `<machine>_<process>_bus_<random>`. Every reply to
    that process's requests arrives there.
- **Threats, ranked** (spike T1–T12):
  1. **Execution commands** (T1–T3). `ExecuteOrderMutationConsumer`, `CompensateOrderMutationConsumer`
     and `ExecuteInventoryRestockConsumer` check nothing about the sender. E1 shows one publish with
     the shared credential refunding ORD-0004, with no saga row.
  2. **The admin credential everywhere** (T10, T11): purge, unbind, create users.
  3. **Forged identities** (T4, T6), SEC-6 as written.
  4. **Forged events, replies and notifications** (T5, T8, T9).
  5. **Reading other services' queues** (T7).
  6. **The domain HTTP reads** (T12): confidentiality only, out of scope (D12).

## D1. Bus rights alone establish trust; no message signing *(Clarifications Q1)*

**Decision.** One RabbitMQ user per participant, with least-privilege rights. The identity fields on
the messages stay as they are, unsigned.

**Rationale.**
- Every participant except the agent host is stopped from stating an identity. The broker enforces
  this with no code in any consumer (E4).
- Signing (b) adds protection in one case only: AgentHost's broker credential leaks but its signing
  key does not. Both live in AgentHost's configuration, so they leak together.
- MassTransit 8.5.12 has no signing API. Its only crypto, `AesCryptoStreamProvider`, is symmetric
  encryption of message data.

**Alternatives considered.**
- **(b) AgentHost signs the identity fields.** Rejected: it needs key distribution and rotation, a
  hand-rolled canonical serialisation, and replay protection, for the gain above.
- **(c) Forward the caller's JWT.** Rejected: it puts live bearer tokens in queues, `_error` queues
  and outbox rows. It makes the orchestrator depend on the issuer's configuration. It still does not
  stop a compromised AgentHost replaying a recent token, short of RFC 8693 token exchange.

**Residual risk, written into SEC-6's closing note.** Separation of duties is enforced against
everything except a compromised AgentHost or a leak of its broker credential.

**Reopen when:**
- the broker or its administrators become a separate trust domain, such as a shared managed broker;
- approvals need non-repudiation, verifiable without trusting AgentHost;
- AgentHost is split into deployables with different trust.

## D2. Every message type has exactly one permitted publisher *(Clarifications Q2)*

**Decision.** Write rights on each type exchange go to exactly one participant:
- **Human-authority messages** go to `agent-host`: `InvestigateOrderRootCause`, `RequestOrderRefund`,
  `RequestOrderCancellation`, `ApproveOrderAction`, `RejectOrderAction`.
- **Execution messages and internal traffic** go to `workflow-orchestrator`: `ExecuteOrderMutation`,
  `ExecuteInventoryRestock`, `CompensateOrderMutation`, `notification-requested`, and every internal
  command and event. The internal ones are `BeginActionValidation`, `ActionValidationCompleted`,
  `BeginOrderActionExecution`, `OrderActionExecutionCompleted`, `BeginInvestigationFanOut`, the three
  `*FindingReported` events, and the requests `RequestOrderFinding`, `RequestInventoryFinding` and
  `RequestProductFinding`.
- **The domain services and the notification service publish to no type exchange.** The domain
  services only reply.

`data-model.md` holds the full declaration.

**Rationale.**
- Closing only the agent host's messages leaves T1–T3, a strictly easier attack.
- The same mechanism covers every type at no extra cost.
- It enforces Constitution Principle III's "All mutations MUST arrive via AMQP from a saga"
  (`constitution.md:53-54`), which today is violated in effect.

## D3. The rights MassTransit needs, and the regex shape

RabbitMQ checks three regexes per user per vhost: configure, write and read. The spike measured each
AMQP operation MassTransit performs (E2–E6):

| Operation | Right |
|---|---|
| `exchange.declare` / `queue.declare`, **including redeclaring an identical existing one** | configure on the name |
| `exchange.delete` / `queue.delete` | configure |
| `queue.bind(Q, X)` | write on Q, read on X |
| `exchange.bind(dest D, source S)` | write on D, read on S |
| `basic.publish` to X | write on X; the default exchange is `amq.default` |
| `basic.consume` / `basic.get` / `queue.purge` on Q | read on Q |

Per role (names are exact, anchored `^(a|b|…)$` with regex metacharacters escaped):

| Role | configure | write | read |
|---|---|---|---|
| Publisher or request client of type T | exchange `Ns:T` | `Ns:T` | none |
| Consumer of T on endpoint E | `E`, `E_error`, `E_skipped`, and `Ns:T` (consume topology declares it) | `E`, `E_error`, `E_skipped` | `E` (queue and exchange), `Ns:T` |
| Every bus, for its own reply endpoint | `<participant>_bus_.*` | same | same |
| Responder to requester R | `<R>_bus_.*` (MassTransit declares the reply exchange before `Send`, E5) | `<R>_bus_.*` | none |

**Consequences.**
- **No privileged topology step** (spike decision 3, a default). MassTransit always declares
  non-passively: receive endpoints redeclare their queue on start (E2), and publishers declare the
  type exchange before the first publish (E3). Each participant therefore keeps configure on its own
  names. Its worst abuse is deleting one of them: a denial of service on its own flows, never a
  forgery.
- **Route-arounds fail with the same regexes** (E4): default-exchange routing, an exchange-to-exchange
  bind into a protected endpoint, a private queue bound to a protected type exchange, and deleting
  another participant's exchange were all refused.
- **A consumer can write its own endpoint exchange**, so OrderService could inject
  `ExecuteOrderMutation` into its own queue. It gains nothing: a compromised OrderService can already
  change its own state.
- **Topic permissions don't apply.** Every MassTransit exchange here is fanout.

## D4. Pin each participant's reply endpoint name

**Decision.** Every bus is configured with
`OverrideDefaultBusEndpointQueueName($"{participant}_bus_{NewId}")`. Responders get configure and
write on `^<requester>_bus_.*` only.

**Rationale.** Without the pin, reply rights can only be `.*_bus_.*`, so any participant could
forge any reply (T9). E5 showed the pinned orchestrator reply refused until the
`^agent-host_bus_.*` grant was added, and then working. An `order-service` user could not write
`agent-host_bus_x`.

## D5. Where the declaration and the generator live (Principle V)

**Decision.**
- **The declaration**, per message type its trust class, publisher, consumers and endpoints, is
  data in `NexusOps.Contracts/Bus/`, beside the messages it names (spike decision 5, a default). It
  is the domain-bound part.
- **The generator** (rights regexes and the definitions document) and **the shared bus helper** live
  in a new library, `NexusOps.Messaging`. Both are generic: they take a declaration and know no
  message type.
  - The five hosts, the AppHost (as a non-resource reference), `NexusOps.Tests` and
    `NexusOps.IntegrationTests` reference it.
  - It depends on `MassTransit.RabbitMQ` 8.5.12, already in the graph.

**Rationale.**
- `DefaultEndpointNameFormatter` is in `MassTransit.dll`, which `NexusOps.Contracts` (Abstractions
  only) does not reference. The declaration therefore carries endpoint names as plain strings, and
  the tests check them against the formatter (D9).
- `NexusOps.ServiceDefaults` is referenced by `NexusOps.Server`, which has no bus, so it is the
  wrong home for a MassTransit dependency.
- The declaration names e-commerce types, so it is listed under ISSUES.md QUA-7 and Constitution
  tension 5 as one more domain-bound surface. Putting it in `AppHost.cs` would deepen QUA-7, so it
  stays out. `AppHost.cs` gains only a generic loop over the participants.

**Alternatives considered.**
- **The table inline in `AppHost.cs`.** Rejected under Principle V.
- **A new domain-pack project.** Rejected: that is QUA-7's refactor, not 028's.

## D6. Aspire wiring: one broker, generated users, per-participant connection strings

**Decision** (spike Q3).
- **Keep `AddRabbitMQ("rabbitmq")`.** Its generated admin user owns the broker and serves Aspire's
  health check, and no service references `rabbitmq` any more.
- **One parameter per participant**: `rabbitmq-<participant>-password`, through
  `AddParameter(name, new GenerateParameterDefault { Special = false, … }, secret: true,
  persist: true)`. Special characters are excluded because the password goes into a URI.
  - Persisted values land in the AppHost's user secrets, as `rabbitmq-password` already does.
  - No manual step is needed (FR-016).
- **One connection-string resource per participant**: `AddConnectionString("rabbitmq-<participant>",
  ReferenceExpression)`, building `amqp://<participant>:{password}@{host}:{port}` from
  `rabbitmq.PrimaryEndpoint`.
  - Each project gets `WithReference(cs, connectionName: "rabbitmq")`, so every service still reads
    `ConnectionStrings:rabbitmq`.
  - No service code changes for credentials, notification-service's included.
  - `WaitFor(rabbitmq)` stays.
- **Users and permissions come from a definitions document generated at run time** and placed in
  the container with `WithContainerFiles("/etc/rabbitmq/", callback)`, together with a `conf.d`
  snippet that sets `load_definitions`.
  - The callback resolves the parameter values, so no password is ever in a tracked file.
  - Plaintext `password` fields are accepted and hashed on import (E8).
- **The document must include Aspire's admin user**, from `UserNameReference` (which resolves to
  `guest`: `UserNameParameter` is null unless a custom user name is given, F0) and
  `PasswordParameter`, with tag `administrator` and a `.*` permission entry, and **vhost `/`**. When definitions load at boot,
  RabbitMQ skips seeding the default user (E8): without the admin, Aspire's health check and
  `WaitFor(rabbitmq)` would never pass.
- **Definitions are additive and applied on every boot.** On a developer's existing volume the old
  `guest` survives, held by no service. Every boot re-applies passwords and permissions.

**Verify first (Foundation task, before any other stream).** The spike designed this from the API
docs; the brief forbade running the AppHost. Three things are unproven:
1. that a `WithContainerFiles` callback can resolve a parameter's value
   (`ParameterResource.GetValueAsync`);
2. that the callback runs again when the container is recreated;
3. that the connection string's host and port expression is right for the services, which run as
   host processes.

*Fallback if 1 or 2 fails:* the AppHost writes the document at startup to a git-ignored path under
`obj/`, and mounts it with `WithBindMount`. The integration fixture then keeps that one mount (the
next paragraph).

**Verdict (T001, F0, 2026-12-10): all three hold, so `WithContainerFiles` is the mechanism and the
fallback was not built.** On a scratch AppHost (Aspire 13.6.5, RabbitMQ 4.3.8):
- the callback resolved both passwords;
- the broker imported the definitions, Aspire's health check passed and `probe` authenticated;
- a restart on the same volume re-ran the callback and re-applied the password, overwriting a changed one;
- a host-process console connected through the DCP proxy's `localhost:<port>`.

It also proved:
- **a volume created without definitions**, as master's AppHost creates one, accepts them on the next
  boot, with both the old admin and the new user authenticating;
- **the offline wiring test runs on a bare `DistributedApplication.CreateBuilder()`**, with no `Build()`,
  no Docker and no DCP, from a plain `ProjectReference` to the AppHost. That reference makes restore pull
  about 310 MB of DCP and dashboard packages.

Two corrections followed:
- the admin user comes from `UserNameReference` (above);
- `WithBusIdentity` adds only the reference, because `WaitFor` does not compile on
  `IResourceBuilder<IResourceWithEnvironment>`, so each project keeps its own `.WaitFor(rabbitmq)`.

One trap: an exception inside the callback is silent, and the broker just shows `FailedToStart`.
Evidence: `_handoff/028-f0/verdict.md`.

**Integration fixture.**
- `WorkflowOrchestratorFixture` strips every `ContainerMountAnnotation` from `rabbitmq` and
  `postgres` (`:169-177`). `WithContainerFiles` uses a different annotation and survives.
- The fixture switches its bus to `GetConnectionStringAsync("rabbitmq-agent-host")`, with the pinned
  `agent-host` bus name from the shared helper. It removes the `agent-host` *project*, but keeps its
  connection-string resource and parameter.

## D7. Refused operations: what happens, and what must be visible

What the spike measured (E2, E3, E7):

| Refused | MassTransit behaviour | Health |
|---|---|---|
| A publish or request (configure or write on the type exchange) | **No throw.** It retries the declare until the caller's token fires. A request client throws `RequestTimeoutException`, which AgentHost already maps to `504` on approve and to timeout text in the tools. It recovers without a restart once the right is granted (E7, 16.7 s). | Bus stays `Healthy` |
| A receive endpoint at start | `StartAsync` throws `ReceiveTransport faulted`, retried every ~8 s | Bus `Unhealthy` |
| A raw `basic.publish` | RabbitMQ closes the **channel** with `403 ACCESS_REFUSED`, naming the user, operation and resource | n/a |

**Decision.**
- **Logs.** The broker already logs every refusal (`access_refused`, with user, operation and
  resource), and MassTransit logs `S-FAULT … ACCESS_REFUSED` on each retry. That satisfies FR-012's
  "log at the bus and in the refused service". No new metric.
- **Connection names.** Each participant's connection is named after it
  (`h.ConnectionName(participant)`), so the broker's log and connection list name the service as
  well as the user (FR-003).
- **FR-013.** It holds through the existing request timeouts. Every publish from the agent host is
  a request client with a timeout. The orchestrator's publishes run inside a consume context, whose
  failure leads to redelivery and the error queue.
- **FR-014.** "As it does today" is read literally. The workflow orchestrator includes the bus in
  readiness (`WorkflowOrchestrator/Program.cs:96`), so a refused endpoint makes it unready. The
  domain services deliberately exclude the bus from readiness (`ServiceDefaults/Extensions.cs:88-92`),
  so a bus misconfiguration does not become an outage of their HTTP reads. For them, the bus health
  check still reports `Unhealthy`, and the log shows the refusal. Nothing changes there.
- **No synthetic permission probe.** It would add a canary message type, and rights for it, to
  detect a deployment error that the tests (D9) catch first.
- **Troubleshooting text.** A missing grant looks like a timeout, so CLAUDE.md's Configuration gains:
  "check the broker log for `access_refused`".

## D8. Bounded replies *(Clarifications Q4)*

**Decision.**
- Every reply the two sagas send goes through one helper, `BoundedReply`, which bounds it with a
  linked token of `BusReplies:SendTimeoutSeconds`: default `5`, valid `1`–`60`, validated at startup
  naming the key. The replies are:
  - the stored-address sends at `OrderActionSaga.cs:164,268` and `OrderInvestigationSaga.cs:139`;
  - the in-context `RespondAsync` calls (`OrderActionSaga.cs:204,213,250,315`), which go to the
    request's `ResponseAddress` and are rewritten as a bounded send to that address with its
    `RequestId`.
- On timeout, the helper logs `bus.reply_dropped` with the reference and the destination exchange
  name (no identity), and returns. The saga's state transition and outbox publishes are unaffected.
  The action's outcome is recorded either way.

**Rationale.**
- A reply address the orchestrator may not configure makes `Send` retry until the consume context is
  cancelled, which is at shutdown. That pins a consumer slot.
- Two things make this reachable once 028 is in:
  - rows stored before the upgrade, whose reply addresses use the old `<machine>_<process>_bus_` form;
  - anyone holding AgentHost's credential, who can name such an address.
- The reply was only ever best-effort, because the requester times out on its own (25 s on approve).
- An option, not a constant, because ISSUES.md QUA-3 already counts nine hardcoded timeouts.

**To verify in implementation.** The `RespondAsync` rewrite must keep MassTransit's `RequestId`
correlation, so that the requesting client still matches the response. A unit test over the
in-memory harness pins both the happy path and a never-completing send endpoint.

## D9. Tests and CI

**Decision.**

**Offline** (`NexusOps.Tests`, runs on fork PRs):
1. **The generator.** For each participant, the configure, write and read regexes match the intended
   names and none of the forbidden ones: `amq.default`, another participant's endpoint, another
   type's exchange, another participant's `_bus_`. Names are built with MassTransit's own
   `DefaultEndpointNameFormatter` and entity-name formatter, not typed by hand.
2. **Coverage.** Every message type in `NexusOps.Contracts.Messages` that is published or requested
   has exactly one publisher in the declaration. A new unpublished type fails the test, naming it
   (FR-015, SC-007).
3. **Registration match.** Each host's bus registration is extracted into a callable extension
   method, `Add<Participant>Bus`, which `Program.cs` calls. The test builds it and compares its
   consumers, endpoints and request clients with the declaration.
4. **The definitions document.** It parses. It contains the admin user (tagged `administrator`) and
   vhost `/`. No participant user carries a tag. Every participant has exactly one permission entry.
5. **The AppHost model.** Read without starting it: each project references only its own
   `rabbitmq-<participant>` connection string, under connection name `rabbitmq`, and no project
   references `rabbitmq` itself.
6. **`BoundedReply`**, and the `BusReplies` option validation.

**Real broker** (`NexusOps.IntegrationTests`, push to master only):
- the existing scenarios run under `agent-host` credentials. This is the test most likely to catch
  a missing grant, which shows up as a timeout;
- a new refusal test. With `rabbitmq-order-service` credentials and a raw `RabbitMQ.Client` channel
  (7.2.2, already transitive), it publishes to `…:ApproveOrderAction` and to `…:ExecuteOrderMutation`.
  Each closes the channel with `403`, and the target order and action are unchanged. Then the normal
  approval executes (FR-018);
- a users-exist check: a connection opens with every participant's connection string.

**CI stays credential-free.** Passwords are generated parameters, created fresh in the integration
job, and the offline tests use names only.

**Risk.** Extracting the five hosts' registrations is a refactor of five `Program.cs` files. It
overlaps QUA-7, so it is kept mechanical: the same calls, moved.

## D10. Rollout and rotation (spike Q6; documented per FR-020)

- **Additive rollout.** Load users and permissions first: the admin stays, so nothing changes. Then
  move services to their own credentials one at a time, in any order. Confirm with
  `rabbitmqctl list_connections user name` that no service connects as the admin. Finally, in
  production, delete or detag `guest`.
- **Locally**, Aspire restarts everything together, and the order does not matter.
- **Rotation.**
  - RabbitMQ authenticates only when a connection opens.
  - Gap-free: two users per participant (`-a`/`-b`, the same rights), rolled alternately.
  - Single-user: `change_password`, update the secret, roll. A reconnect in between retries with
    backoff.
  - Locally: delete the persisted parameter, and the next run regenerates it.
- **Production artefact.** The same generated definitions document, mounted from a Kubernetes Secret
  at `load_definitions`. Alternatively, RabbitMQ's Messaging Topology Operator `User`/`Permission`
  resources, or a managed broker's API. Kubernetes wiring waits for the manifests work (spike
  decision 6, a default).
- **Audit.** Recommend `rabbitmq_event_exchange` for production only. It is not enabled locally.

## D11. Out of scope, and the register *(Clarifications Q3, Q5; spike decision 9)*

| Item | Register |
|---|---|
| Domain services' HTTP reads (T12) | new **SEC-8** (`medium`). Its options: NetworkPolicy, client-credential JWTs from 025's issuer, mTLS. Aspire 13.6.5 has no service-to-service authentication. |
| Broker network isolation and AMQP TLS | one new entry (`medium`). SEC-6's "network policy" bullet closes as deferred to the Kubernetes work. |
| `CompensateOrderMutation` accepts any target status (T2's residue) | new entry (`low`), linked to REL-5 |
| AgentHost compromise or credential leak can mint any identity | SEC-6's closing note (D1) |
| The declaration as a domain-bound surface | added to QUA-7 and tension 5 |
| Signing and token forwarding | this file, D1 |
| Rotation automation, `rabbitmq_event_exchange` | runbook notes only |

## D12. Constitution check

| Principle | Effect | Amendment |
|---|---|---|
| I. Cognition vs durability | No LLM, prompt or workflow logic moves. The orchestrator gains no identity configuration. | No |
| II. Curated tools | Unaffected. | No |
| III. Approval-gated side effects | **Strengthened.** "All mutations MUST arrive via AMQP from a saga" becomes broker-enforced. | No |
| IV. Message-driven, full guarantees | Same topology, durable entities and outbox. Retry and dead-letter names are granted. | No |
| V. Domain pluggability | The declaration is domain-bound. It is placed beside the contracts (D5) and recorded under QUA-7 and tension 5. | No; tension 5 stays open |
| VI. Observability | Connection names, broker refusal logs and `bus.reply_dropped`. Bus health is unchanged. | No |
| Tech stack | MassTransit and RabbitMQ unchanged. `RabbitMQ.Client` is used directly only in tests. | No |
