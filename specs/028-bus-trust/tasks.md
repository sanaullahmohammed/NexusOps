---

description: "Task list for feature 028, trust between services and the message bus"
---

# Tasks: Trust Between Services and the Message Bus

**Input**: Design documents from `/specs/028-bus-trust/`

**Prerequisites**: [plan.md](plan.md), [spec.md](spec.md), [research.md](research.md),
[data-model.md](data-model.md), [contracts/](contracts/), [quickstart.md](quickstart.md)

**Tests**: Required. FR-015 and FR-018 demand them, as do SC-001, SC-006 and SC-007.
- Offline tests (`NexusOps.Tests`) need no broker and no credential.
- Real-broker tests (`NexusOps.IntegrationTests`) run on Docker, and in CI only on a push to master.
- Within each story, write the tests first and expect them to fail (a compile failure counts).

D-numbers refer to [research.md](research.md), and E-numbers to the spike's experiments it cites.

**Organization**: by user story, after a Foundation phase that is large on purpose. Every story's
rights come from one declaration and one generator, and nothing can be shown on a real broker until
the hosts and the AppHost use them. Stories 1–3 are therefore mostly *proofs*: the offline rights
tests and the real-broker refusal tests for their class of message. Story 4 adds the code it needs.

| Plan stream | Where |
|---|---|
| F0. Verify provisioning | Phase 1 (T001) |
| Foundation | Phase 2, core (T005–T014) |
| A. Host registrations | Phase 2 (T015–T020), plus T036 in Phase 6 |
| B. AppHost wiring | Phase 2 (T021–T024) |
| C. Bounded replies | Phase 6 (T037–T041) |
| D. notification-service | Phase 6 (T042) |
| E. Integration tests | Phase 2 (T024's fixture, T025), then the stories' real-broker tasks |
| Docs, live drill | Phase 1 (the before half, T002), then Phase 7 |

**Shared files, settled.**
- `NexusOps.WorkflowOrchestrator/Program.cs`: lane A owns it (T019). Lane C's one-line
  `AddBusReplies` call (T038) is applied at integration, after T019.
- `NexusOps.IntegrationTests/BusRefusalTests.cs`: one file, written by T027, then extended in order
  by T030 and T033. They are not parallel.
- `NexusOps.Contracts/Bus/BusDeclaration.cs`: Foundation writes it, and later tasks only read it. If a
  story's test exposes a wrong row, the fix goes back through the Foundation lane's owner.

## Format: `- [ ] [TaskID] [P?] [Story?] Description with file path`

- **[P]**: can run in parallel (different files, no dependency on an incomplete task)
- **[Story]**: US1–US4, as in spec.md

## Standing rules for every task

- **Workers never commit, never push, and never write Claude memory.**
- **Never run `dotnet user-secrets` or `dotnet user-jwts`** against any project in this repository.
  Never read `secrets.json`, or the AppHost's user secrets, where the bus passwords now persist.
  Developers mint tokens. A credential needed in a script is read from a running process's
  environment into a variable and never printed.
- **No password, `amqp://user:pass@` URI or bearer token** in any tracked file, log excerpt,
  transcript or summary.
- **Docker:** run `NexusOps.IntegrationTests`, or the AppHost, only in the lane that owns that step,
  and never two at once. Scratch containers are named `f0028-*` and removed afterwards.
- **Version pins:** MassTransit packages stay at `8.5.12`, and Aspire at `13.6.5`.

---

## Phase 1: Setup

**Purpose**: settle research D6's unknowns before any AppHost code; record the "before" half of the
drill on the untouched system; create the new library.

- [X] T001 F0: prove the AppHost provisioning in a **scratch** AppHost, `/home/sleipnir/projects/NexusOps.worktrees/_handoff/028-f0/`. It gets its own freshly generated `UserSecretsId`, Aspire 13.6.5 and `Aspire.Hosting.RabbitMQ` 13.6.5, and is never the repository's AppHost. Build: `AddRabbitMQ("rabbitmq").WithManagementPlugin()`; one participant password via `AddParameter("rabbitmq-probe-password", new GenerateParameterDefault { MinLength = 24, Special = false }, secret: true, persist: true)`; `AddConnectionString("rabbitmq-probe", ReferenceExpression.Create($"amqp://probe:{pw}@{rabbitmq.PrimaryEndpoint.Property(EndpointProperty.HostAndPort)}"))`; and `WithContainerFiles("/etc/rabbitmq/", callback)` writing `conf.d/20-nexusops-definitions.conf` and `nexusops-definitions.json`. The JSON holds the admin user from `UserNameParameter`/`PasswordParameter` (tag `administrator`), user `probe` with the parameter's plaintext value, vhost `/`, and both permission entries. Plus one tiny console project referencing `rabbitmq-probe` as `rabbitmq` that opens a connection and exits. Answer, with evidence in `_handoff/028-f0/verdict.md`:
  1. Does the callback resolve the parameter values (`GetValueAsync`)?
  2. Does the broker boot, with Aspire's health check passing? Does `probe` authenticate (`rabbitmqctl authenticate_user probe "$PW"` inside the container, the password from the console process's environment, never printed)?
  3. Stop and restart the scratch AppHost with a persistent data volume: does the callback run again and re-apply?
  4. Does the console connect with the host and port from the connection string?
  5. **A volume from before 028.** Start a fresh data volume *without* the definitions, as master's AppHost does, so RabbitMQ seeds the default user. Stop. Start again *with* the definitions on the same volume. Do both the admin and `probe` authenticate, and does Aspire's health check pass?
  6. **The offline wiring test is feasible.** In a scratch xUnit project, reference the scratch AppHost, call `DistributedApplication.CreateBuilder()`, apply the same bus-identity helpers, and read `builder.Resources` without calling `Build()`. Does this run with no Docker and no DCP, as the dotnet CI job requires? T023 depends on the answer.

  If 1 or 3 fails, also prove the fallback: the AppHost writes both files to a git-ignored directory under `obj/` at startup and mounts it with `WithBindMount`. State which mechanism T022 uses, and update research.md D6's "Verify first" paragraph with the verdict. Remove the `f0028-*` containers and volumes afterwards.
- [X] T002 Live drill, **before** half, on master `50f3666` in the main worktree with the developer's real AppHost, and the same data volumes the after half will use. Build the raw-AMQP probe in `_handoff/028-drill/amqp-probe/`, adapted from `_handoff/028-bus-trust-spike-scratch/bustrust/`, and write `_handoff/028-drill/drill-before.sh` from quickstart.md §4. Run steps 1–5, 7 and 8 in their "Before" column, plus step 9's setup: leave one refund request pending, for after the switch. Credentials come from `/proc/<pid>/environ` (`ConnectionStrings__rabbitmq`) and are never echoed. Before the fix they are all `guest`. alice's and bob's tokens come from the developer (`_handoff/025-drill/mint-tokens.sh`). Log to `_handoff/028-drill/before-drill.log`. Stop the AppHost afterwards, keeping its volumes.
- [X] T003 Create the class library `NexusOps.Messaging/NexusOps.Messaging.csproj` (net10.0, nullable enabled):
  - `PackageReference` `MassTransit.RabbitMQ` `8.5.12`, and a `ProjectReference` to `NexusOps.Contracts`;
  - the per-project `NexusOps.Messaging/.gitignore` (`bin/`, `obj/`, `out/`, `*.nupkg`, `*.lscache`);
  - `dotnet sln NexusOps.sln add`, and the project added to `NexusOps.deployable.slnf`'s list.
- [X] T004 Reference `NexusOps.Messaging` from `NexusOps.AgentHost`, `NexusOps.WorkflowOrchestrator`, `NexusOps.OrderService`, `NexusOps.InventoryService`, `NexusOps.ProductService`, `NexusOps.Tests` and `NexusOps.IntegrationTests` (`.csproj` files). Reference both `NexusOps.Contracts` and `NexusOps.Messaging` from `NexusOps.AppHost/NexusOps.AppHost.csproj` with `IsAspireProjectResource="false"`. `dotnet build NexusOps.deployable.slnf` passes.

**Checkpoint**: F0 has a verdict, the before log exists, and the solution builds with the empty library.

---

## Phase 2: Foundational (blocks every story)

**Purpose**: the declaration, the generator, the shared bus helper, every host and the AppHost using
them, and the integration fixture on `agent-host`'s credentials. At the end, the system runs with
per-participant users and every existing test passes.

### The declaration (`NexusOps.Contracts/Bus/`, data only; data-model.md)

- [X] T005 [P] Create `NexusOps.Contracts/Bus/BusParticipant.cs`: string constants `AgentHost = "agent-host"`, `WorkflowOrchestrator = "workflow-orchestrator"`, `OrderService = "order-service"`, `InventoryService = "inventory-service"`, `ProductService = "product-service"` and `NotificationService = "notification-service"`, plus `IReadOnlyList<string> All`. XML doc: the name is the Aspire resource name, the RabbitMQ user, the connection name and the `<name>_bus_` prefix.
- [X] T006 [P] Create `NexusOps.Contracts/Bus/MessageRoute.cs`: `enum TrustClass { HumanAuthority, Execution, Internal }`, `enum RouteKind { Publish, Request }`, `sealed record ConsumerEndpoint(string Name, string Owner)`, and `sealed record MessageRoute(Type MessageType, TrustClass TrustClass, string Publisher, RouteKind Kind, IReadOnlyList<ConsumerEndpoint> Consumers)` with a computed `EntityName`: `[EntityName]` when present, else `$"{Namespace}:{Name}"`.
- [X] T007 Create `NexusOps.Contracts/Bus/BusDeclaration.cs`:
  - `IReadOnlyList<MessageRoute> Routes`, with exactly the 20 rows of data-model.md's declaration table: the trust classes, publishers, kinds and endpoint names as written there;
  - `IReadOnlyList<Type> ResponseTypes`: `OrderActionDecisionResult`, `OrderMutationExecuted`, `OrderMutationCompensated`, `InventoryRestockExecuted`;
  - `NotificationExchange = "notification-requested"` and `NotificationQueue = "notification-service.notification-requested"`.

  XML doc: it is domain-bound (Principle V, QUA-7), and is the single source of every participant's rights.

### Tests first (expect compile failures until T011–T013)

- [X] T008 [P] Write `NexusOps.Tests/Bus/BusDeclarationCoverageTests.cs`:
  - every `record` in namespace `NexusOps.Contracts.Messages` except `InventoryRestockLine` is in exactly one of `Routes` (by `MessageType`) or `ResponseTypes`, and a missing type fails naming it;
  - each route has exactly one publisher, which is in `BusParticipant.All`;
  - `EntityName` equals what MassTransit's RabbitMQ entity-name formatter produces for the type (`notification-requested` for `NotificationRequested`);
  - each consumer endpoint that is not a manual saga endpoint equals `DefaultEndpointNameFormatter.Instance.Consumer<TConsumer>()` for the consumer class that serves it (`ExecuteOrderMutationConsumer`, `OrderActionValidationConsumer` and so on, listed in the test);
  - `NotificationExchange` and `NotificationQueue` equal the `EXCHANGE_NAME` and `QUEUE_NAME` constants parsed from `notification-service/src/amqpConsumer.ts`, located from the repository root.
- [X] T009 [P] Write `NexusOps.Tests/Bus/RabbitMqRightsGeneratorTests.cs`, covering the generator's mechanics only; the per-story rules are T026, T029 and T032:
  - each column is one anchored `^(…)$` alternation;
  - literal names are `Regex.Escape`d, so `.` in `notification-service.notification-requested` matches only itself;
  - an empty column is `^$`;
  - output is deterministic;
  - every participant in `BusParticipant.All` gets exactly one entry;
  - a full-output snapshot equals the checked-in `NexusOps.Tests/Bus/Snapshots/rabbitmq-rights.txt`. Create the file from the first green run, after reviewing it against contracts/bus-rights.md's shape table.
- [X] T010 [P] Write `NexusOps.Tests/Bus/DefinitionsDocumentTests.cs`, given fake passwords:
  - the generated JSON parses;
  - `users` holds the admin (the given name, tag `administrator`) and one user per participant with tags `""` and its given plaintext password;
  - `vhosts` holds `/`;
  - `permissions` holds admin `.* .* .*` and exactly one entry per participant, equal to the generator's output;
  - the `conf.d` snippet is `load_definitions = /etc/rabbitmq/nexusops-definitions.json`;
  - no participant entry has `.*` in any column.

### Implementation

- [X] T011 Implement `NexusOps.Messaging/BusTopology/RightsGenerator.cs`: `IReadOnlyDictionary<string, ParticipantRights> Generate(IReadOnlyList<MessageRoute> routes)`, where `ParticipantRights(string Configure, string Write, string Read)`, following data-model.md's ParticipantRights rules exactly:
  - publisher → configure and write on `EntityName`;
  - consumer endpoint owner → configure on the endpoint, its `_error` and `_skipped` pair, and the consumed `EntityName`; write on the endpoint and its pair; read on the endpoint and the consumed `EntityName`;
  - every participant except `notification-service` → configure, write and read on `<self>_bus_.*`;
  - for each `Request` route, each consumer owner → configure and write on `<publisher>_bus_.*`;
  - `notification-service` → the literal exchange and queue names, as in data-model.md.

  It knows no message type by name. T008–T010 pass.
- [X] T012 Implement `NexusOps.Messaging/BusTopology/DefinitionsDocument.cs`: `string BuildJson(string adminUser, string adminPassword, IReadOnlyDictionary<string, string> participantPasswords, IReadOnlyDictionary<string, ParticipantRights> rights)` with `System.Text.Json`, and `const string ConfSnippet`, with the conf and JSON paths as constants. T010 passes.
- [X] T013 Implement `NexusOps.Messaging/NexusOpsBusExtensions.cs`: `void UseNexusOpsHost(this IRabbitMqBusFactoryConfigurator cfg, string participant, IConfiguration configuration)`. It reads `GetConnectionString("rabbitmq")`, throwing the same `InvalidOperationException` text the hosts throw today when it is missing. It calls `cfg.Host(new Uri(cs), h => h.ConnectionName(participant))` and `cfg.OverrideDefaultBusEndpointQueueName($"{participant}_bus_{NewId.NextGuid():N}")`. Add an overload taking the connection string directly, for the integration fixture.
- [X] T014 Foundation checkpoint: `dotnet build NexusOps.deployable.slnf` and `dotnet test NexusOps.deployable.slnf` pass, the existing tests plus T008–T010. Export `_handoff/028-impl/028-foundation.patch` (`git diff`, plus the new files) for lanes A, B and C.

### Host registrations (lane A; each moves the existing `AddMassTransit` body call for call, then swaps `Host(...)` for `UseNexusOpsHost`)

- [X] T015 [P] AgentHost: create `NexusOps.AgentHost/Messaging/AgentHostBus.cs` with `IServiceCollection AddAgentHostBus(this IServiceCollection services, IConfiguration configuration)`. It holds both request clients, their timeouts and their comment, unchanged, and `UsingRabbitMq` with `cfg.UseNexusOpsHost(BusParticipant.AgentHost, configuration)` and `ConfigureEndpoints`. `NexusOps.AgentHost/Program.cs` calls it in place of the inline block.
- [X] T016 [P] OrderService: create `NexusOps.OrderService/Messaging/OrderServiceBus.cs`, `AddOrderServiceBus(...)`, with its three consumers and `UseNexusOpsHost(BusParticipant.OrderService, …)`. `NexusOps.OrderService/Program.cs` calls it.
- [X] T017 [P] InventoryService: create `NexusOps.InventoryService/Messaging/InventoryServiceBus.cs`, `AddInventoryServiceBus(...)`, with its two consumers. `NexusOps.InventoryService/Program.cs` calls it.
- [X] T018 [P] ProductService: create `NexusOps.ProductService/Messaging/ProductServiceBus.cs`, `AddProductServiceBus(...)`, with its one consumer. `NexusOps.ProductService/Program.cs` calls it.
- [X] T019 WorkflowOrchestrator: create `NexusOps.WorkflowOrchestrator/Messaging/WorkflowOrchestratorBus.cs`, `AddWorkflowOrchestratorBus(...)`. It holds `AddOrderInvestigationSaga`, `AddOrderActionSaga`, `ConfigureEndpoints` with both `Exclude<…SagaState>`, the two manual `ReceiveEndpoint`s with `UseEntityFrameworkOutbox`, and every explanatory comment, moved verbatim. `NexusOps.WorkflowOrchestrator/Program.cs` calls it. The migration order and `MapDefaultEndpoints(includeMassTransitInReadiness: true)` stay in `Program.cs`, unchanged.
- [X] T020 Lane A checkpoint: `dotnet test NexusOps.deployable.slnf` passes with no test changed. If a test host built a bus inline and broke, adapt it to call the new extension, and list it in `_handoff/028-impl/lane-a-progress.md`.

### AppHost wiring (lane B; follows T001's verdict)

- [X] T021 [P] Create `NexusOps.AppHost/BusIdentity.cs`. It holds `IResourceBuilder<ConnectionStringResource> AddBusIdentity(this IDistributedApplicationBuilder builder, IResourceBuilder<RabbitMQServerResource> rabbitmq, string participant)`, which creates `rabbitmq-<participant>-password` (generated, `Special = false`, secret, persisted) and `rabbitmq-<participant>` (`amqp://<participant>:{pw}@{host:port}`, the expression T001 proved). It also holds `WithBusIdentity<T>(this IResourceBuilder<T> project, IResourceBuilder<ConnectionStringResource> cs) where T : IResourceWithEnvironment` = `WithReference(cs, connectionName: "rabbitmq")`. Each project keeps its own `.WaitFor(rabbitmq)` in `AppHost.cs`: `WaitFor` does not compile on `IResourceBuilder<IResourceWithEnvironment>` (T001's verdict). It names no message type.
- [X] T022 Wire `NexusOps.AppHost/AppHost.cs`:
  - loop over `BusParticipant.All` calling `AddBusIdentity`;
  - attach the definitions to `rabbitmq` by T001's verdict mechanism, from `RightsGenerator.Generate(BusDeclaration.Routes)` and `DefinitionsDocument.BuildJson(...)`, resolving the admin and participant passwords from their parameters;
  - replace each `.WithReference(rabbitmq)` (order-service, inventory-service, product-service, workflow-orchestrator, notification-service, agent-host) with `.WithBusIdentity(<its cs>, rabbitmq)`;
  - `rabbitmq` keeps `WithManagementPlugin().WithDataVolume()`, and no project references it.

  Put the wiring in `ConfigureBusIdentities(...)` (T023), called once from `AppHost.cs`.
- [X] T023 [P] Write `NexusOps.Tests/Bus/AppHostBusWiringTests.cs` on a **bare** `DistributedApplication.CreateBuilder()`: no `Aspire.Hosting.Testing`, no `Build()`, nothing started. T022 factors the AppHost's bus wiring into one method, `ConfigureBusIdentities(IDistributedApplicationBuilder, IResourceBuilder<RabbitMQServerResource>, IReadOnlyDictionary<string, IResourceBuilder<IResourceWithEnvironment>> participants)`, which both `AppHost.cs` and this test call. The test passes one stand-in resource per participant and asserts:
  - each participant references exactly one connection string, `rabbitmq-<its name>`, under connection name `rabbitmq`;
  - nothing references `rabbitmq` directly;
  - `rabbitmq` carries the definitions annotation.

  `NexusOps.Tests` gains a plain `ProjectReference` to `NexusOps.AppHost`. If T001's step 6 says this cannot run offline, move `ConfigureBusIdentities` into a small `NexusOps.AppHost.Bus` library that both reference, and record the change in `_handoff/028-impl/lane-b-progress.md`.
- [X] T024 Update `NexusOps.IntegrationTests/WorkflowOrchestratorFixture.cs`:
  - build the bus from `GetConnectionStringAsync("rabbitmq-agent-host")` with `cfg.UseNexusOpsHost(BusParticipant.AgentHost, connectionString)`;
  - keep the `rabbitmq-agent-host` connection string and parameter when removing the `agent-host` project;
  - make sure the mount-stripping loop removes data volumes only, never the definitions (if T001 chose a bind mount, keep that one by its source path);
  - add `public Task<string> GetBusConnectionStringAsync(string participant)` for the refusal tests.

  The remaining resource list is unchanged.
- [X] T025 Integration checkpoint, main worktree, after lanes A and B are merged in: `dotnet test NexusOps.deployable.slnf` passes, and `dotnet test NexusOps.IntegrationTests` passes **5/5 under the new users**. This is the proof that the generated rights suffice for every existing flow (FR-009, SC-004). A failure here is usually a missing grant that surfaces as a timeout: read the fixture's broker log for `access_refused` and fix the declaration (T007).

**Checkpoint**: every participant connects as itself, no project holds the admin credential, and
every existing test passes.

---

## Phase 3: User Story 1 — Only the workflow can make a domain service change data (Priority: P1) 🎯 MVP

**Goal**: execution, compensation, restock and notification messages are accepted only from
`workflow-orchestrator`, however they are sent.

**Independent Test**: spec.md Story 1. On a real broker, an `ExecuteOrderMutation` from `order-service` and from `agent-host` is refused with `403`, and the order is unchanged. An approved refund still executes.

### Tests (write first)

- [X] T026 [P] [US1] Write `NexusOps.Tests/Bus/ExecutionRightsTests.cs` against `RightsGenerator.Generate(BusDeclaration.Routes)`. For every `TrustClass.Execution` route, only `workflow-orchestrator`'s write regex matches its `EntityName`. No participant's write regex matches `amq.default`. For each execution consumer endpoint (`ExecuteOrderMutation`, `CompensateOrderMutation`, `ExecuteInventoryRestock`, `notification-service.notification-requested`), only its owner's write regex matches the endpoint name, so an exchange-to-exchange bind into it is refused for everyone else.
- [X] T027 [US1] Create `NexusOps.IntegrationTests/BusRefusalTests.cs`, in the fixture's collection.
  - **Helper.** `AssertPublishRefusedAsync(string participant, string exchange, string routingKey, string expectedResource)`. It opens a raw `RabbitMQ.Client` connection with `GetBusConnectionStringAsync(participant)`, `BasicPublishAsync`es a small JSON body, and asserts that the channel closes with reply code `403` and a reply text naming `expectedResource`.
  - **Cases:**
    - `…:ExecuteOrderMutation` as `order-service`, and as `agent-host`;
    - `…:CompensateOrderMutation` as `inventory-service`;
    - `…:ExecuteInventoryRestock` as `order-service`;
    - `notification-requested` as `agent-host`;
    - `…:OrderActionExecutionCompleted` as `order-service`;
    - `…:OrderFindingReported` as `inventory-service`;
    - the default exchange `""` with routing key `ExecuteOrderMutation` as `agent-host`, expecting `amq.default`.
  - **Afterwards**, `CreateOrderServiceClient()` shows the target order unchanged. Use an eligible seed order no other integration test uses, chosen from `OrderSeedData`, for example ORD-0002, ORD-0006 or ORD-0008.
  - **Last**, a refund on that order, requested and approved through the fixture's `agent-host` request clients, executes.

### Implementation

- [X] T028 [US1] Run T026, and T027 (Docker, main worktree, nothing else running). Any failure is fixed in `NexusOps.Contracts/Bus/BusDeclaration.cs` (T007) or `RightsGenerator.cs` (T011), never by weakening a test. Record the results in `_handoff/028-impl/progress.md`.

**Checkpoint**: Story 1's threat, T1–T3 and T8, is closed and proven on a real broker.

---

## Phase 4: User Story 2 — Only the agent host can request or decide an action (Priority: P1)

**Goal**: requests and decisions, with their identities, are accepted only from `agent-host`.

**Independent Test**: spec.md Story 2. A forged approval for alice's pending refund from another participant is refused, and the action stays pending with no decider. bob's approval through the agent host then executes and records both identities.

### Tests (write first)

- [X] T029 [P] [US2] Write `NexusOps.Tests/Bus/HumanAuthorityRightsTests.cs`. For every `TrustClass.HumanAuthority` route, only `agent-host`'s write regex matches its `EntityName`, and `workflow-orchestrator`, the most privileged other participant, is explicitly asserted not to match. No participant but `workflow-orchestrator` can write `OrderActionSagaState` or `OrderInvestigationSagaState`.
- [X] T030 [US2] Extend `NexusOps.IntegrationTests/BusRefusalTests.cs`, after T027:
  - create a pending refund through the fixture's `agent-host` request client, with requester alice;
  - `AssertPublishRefusedAsync`:
    - `…:ApproveOrderAction` as `order-service`;
    - `…:RejectOrderAction` as `inventory-service`;
    - `…:RequestOrderRefund` and `…:InvestigateOrderRootCause` as `workflow-orchestrator`;
  - `ReadOrderActionRowAsync` shows the action still `AwaitingApproval` with `DecidedBy*` null;
  - approve as bob through `agent-host`: the outcome is `Executed`, and the row records requester alice and decider bob.
  - **Not silent (FR-012, FR-013, SC-005).** Build a small MassTransit bus with `UseNexusOpsHost(BusParticipant.OrderService, <order-service's connection string>)`, a logger that captures output, and a request client for `ApproveOrderAction` with a 5 s timeout. Send an approval for the pending reference, before bob's approval above. Assert that:
    - it throws `RequestTimeoutException` within 7 s, rather than hanging or succeeding;
    - a captured MassTransit log line contains `ACCESS_REFUSED` and `NexusOps.Contracts.Messages:ApproveOrderAction`;
    - the action is still `AwaitingApproval`.

  Use its own eligible seed order.

### Implementation

- [X] T031 [US2] Run T029 and T030, plus the existing `ActionSaga_*` integration scenarios, including 025's requester-less case. Fix failures in the declaration only. Record the results in `_handoff/028-impl/progress.md`.

**Checkpoint**: SEC-6 as written is closed: no participant but the agent host can state a requester
or a decider.

---

## Phase 5: User Story 3 — Each service reads only its own messages and cannot change the bus (Priority: P2)

**Goal**: no reading, tapping, rebinding or deleting across participants, no forged replies, and no
administrator among the participants.

**Independent Test**: spec.md Story 3. As `order-service`, tapping approvals, reading the saga's queue, deleting another participant's exchange and writing into another's reply endpoint are all refused. Its own commands still arrive.

### Tests (write first)

- [X] T032 [P] [US3] Write `NexusOps.Tests/Bus/IsolationRightsTests.cs` against the generator's output:
  - a participant's read regex matches only its own endpoints, the type exchanges it consumes, and its own `_bus_`;
  - configure never matches another participant's endpoint, or another participant's `_bus_` unless it serves that participant's requests;
  - replies: only the consumers of `agent-host`'s `Request` routes can write `agent-host_bus_…`, and only the domain services can write `workflow-orchestrator_bus_…`;
  - no regex is, or contains, an unanchored `.*_bus_.*` wildcard;
  - `DefinitionsDocument` gives every participant `tags = ""`.
- [X] T033 [US3] Extend `NexusOps.IntegrationTests/BusRefusalTests.cs`, after T030, with raw-client probes, each expecting channel close `403` with the named resource:
  - `order-service` binds its own queue `RequestOrderFinding` to `…:ApproveOrderAction`: read refused on the exchange;
  - `agent-host` `BasicGetAsync` on `OrderActionSagaState`: read refused;
  - `order-service` `ExchangeDeleteAsync("OrderActionSagaState")`: configure refused;
  - `order-service` publishes to an exchange named `agent-host_bus_probe`: write refused.

  Then the investigation happy path still completes, as proof that nothing was removed.
- [X] T034 [P] [US3] Write `NexusOps.IntegrationTests/BusUsersExistTests.cs`. For each of the six participants, a raw connection opens with `GetBusConnectionStringAsync(participant)` and closes cleanly. T010 already checks tags and administrator rights offline; this test does not use the management API.

### Implementation

- [X] T035 [US3] Run T032–T034. Fix failures in the generator (T011) or the declaration (T007) only. Record the results in `_handoff/028-impl/progress.md`.

**Checkpoint**: confidentiality and routing threats T7, T9 and T10/T11 are closed.

---

## Phase 6: User Story 4 — A refused or misconfigured participant is visible, and never stalls the workflow (Priority: P2)

**Goal**: the declaration cannot drift from the code, an undeliverable reply is bounded, and every
connection names its service.

**Independent Test**: spec.md Story 4. Offline: the registration-match test fails on a drifted consumer. A never-completing reply is dropped within the bound and logged, and the saga takes its next message.

### Tests (write first)

- [X] T036 [P] [US4] Write `NexusOps.Tests/Bus/BusRegistrationMatchTests.cs`. For each of the five .NET participants:
  - build a `ServiceCollection` with an in-memory configuration holding a dummy `ConnectionStrings:rabbitmq`;
  - call its `Add<Participant>Bus` from T015–T019;
  - read the registered consumers, sagas and request clients from the container's MassTransit registrations, without starting a bus;
  - assert equality with what `BusDeclaration.Routes` says that participant consumes and publishes as `Request`. A consumer or request client missing from the declaration, or vice versa, fails, naming it.

  Orchestrator note: its saga endpoints are the manual `OrderActionSagaState` and `OrderInvestigationSagaState`. Its Postgres DbContexts may need in-memory stand-ins, or a dummy connection string, since no connection is opened.
- [X] T037 [P] [US4] Write `NexusOps.Tests/WorkflowOrchestrator/BusRepliesOptionsValidationTests.cs`. `SendTimeoutSeconds` must be valid in 1–60, with a default of 5. `0`, `61` and non-integers stop a host built with `AddBusReplies(config)` + `ValidateOnStart`, and the message names `BusReplies:SendTimeoutSeconds`. Follow `ChatGuardrailOptionsValidator`'s tests as the precedent.
- [X] T038 [P] [US4] Write `NexusOps.Tests/WorkflowOrchestrator/BoundedReplyTests.cs`:
  - (a) `BoundedReply.SendAsync` to an endpoint whose `Send` never completes returns within `SendTimeoutSeconds` + 1 s, does not throw, and logs one `bus.reply_dropped` Warning with `Reference`, `Destination` and `TimeoutSeconds`, and no identity fields (capture with the existing `CapturingLoggerProvider` pattern);
  - (b) a normal send preserves `RequestId`;
  - (c) with MassTransit's in-memory test harness, an `OrderActionSaga` approval whose response address is unreachable still commits the saga's transition, and the next message on the endpoint is consumed;
  - (d) a request client in the harness still receives the saga's response, proving correlation after the `RespondAsync` rewrite.

  Use a fake `ISendEndpointProvider`/`ISendEndpoint` for (a), and the harness for (c) and (d).

### Implementation

- [X] T039 [US4] Create `NexusOps.WorkflowOrchestrator/Messaging/BusRepliesOptions.cs`. It holds the options class (`SendTimeoutSeconds`, default 5), its `IValidateOptions` validator naming the key, and `IServiceCollection AddBusReplies(this IServiceCollection, IConfiguration)`, which binds `BusReplies` with `ValidateOnStart`. **At integration, after T019**, add `builder.Services.AddBusReplies(builder.Configuration);` to `NexusOps.WorkflowOrchestrator/Program.cs`. T037 passes.
- [X] T040 [US4] Create `NexusOps.WorkflowOrchestrator/Messaging/BoundedReply.cs`: `static Task SendAsync<T>(ConsumeContext context, Uri address, T message, Guid? requestId, TimeSpan timeout, ILogger logger, Guid reference) where T : class`.
  - It runs `GetSendEndpoint` and `Send` under a token linked to `context.CancellationToken` and cancelled after `timeout`, setting `RequestId` when present.
  - On that timeout's cancellation, and only then, it logs `bus.reply_dropped` and returns. A source-generated `[LoggerMessage]` in the same folder is fine.
  - T038 (a) and (b) pass.
- [X] T041 [US4] Route every saga reply through `BoundedReply`, with the timeout from `IOptions<BusRepliesOptions>` and the saga's correlation id as `Reference`:
  - `NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs`: the stored-address sends at ~:164 and ~:268, and the four `context.RespondAsync(...)` calls at ~:204, ~:213, ~:250 and ~:315, which become a bounded send to `context.ResponseAddress` with `context.RequestId`;
  - `NexusOps.WorkflowOrchestrator/OrderInvestigation/OrderInvestigationSaga.cs`, ~:139.

  Behaviour on success is unchanged. T038 (c) and (d) pass, and every existing saga test passes.
- [X] T042 [P] [US4] In `notification-service/src/amqpConsumer.ts`, pass `{ clientProperties: { connection_name: "notification-service" } }` to `amqp.connect`. Then run `npm run typecheck` and `npm run lint`, if a lint script exists, in `notification-service/`.

- [X] T042a [US4] **Bound agent-host's bus requests, send included (FR-013; found by T028's run).** MassTransit's request timeout starts only once the send completes, and a send the broker refuses retries for ever until a cancellation token fires (spike E6/E7). The integration run hung 3 hours on T030's "not silent" case. Agent-host's `/approve`, `/reject` and three bus tools pass only the caller's own token, so a refused publish would leave the caller waiting until they give up. Fix:
  - `NexusOps.Messaging/BoundedRequest.cs`: `Task<Response<TResponse>> GetBoundedResponse<TRequest, TResponse>(this IRequestClient<TRequest> client, TRequest message, TimeSpan timeout, CancellationToken cancellationToken)`. It links the caller's token with one cancelled after `timeout`. If its own timer fired, it throws MassTransit's `RequestTimeoutException`, so existing handlers map it unchanged. If the caller's token fired, the `OperationCanceledException` propagates as before.
  - `NexusOps.AgentHost/Messaging/AgentHostBus.cs`: the approve (25 s) and reject (5 s) timeouts become public constants, used both at registration and by the endpoints.
  - `NexusOps.AgentHost/Endpoints/ApprovalEndpoints.cs` and `NexusOps.AgentHost/Tools/OrderTools.cs`: the five `GetResponse` calls use `GetBoundedResponse` with the same timeout as their client. Responses and messages are unchanged.
  - Tests, first: `NexusOps.Tests/Bus/BoundedRequestTests.cs`, with a fake `IRequestClient<T>` whose send never completes. It throws `RequestTimeoutException` within timeout + 1 s. A cancelled caller token propagates. A normal response passes through. An approval-endpoint case returns 504 within the bound.
  - `NexusOps.IntegrationTests/BusRefusalTests.cs`, T030's "not silent" case: use `GetBoundedResponse` (5 s), and assert `RequestTimeoutException` within 7 s. Always stop that test bus in a `finally` with a bounded token.

**Checkpoint**: FR-011 to FR-015 hold. Refusals are visible at the broker and in MassTransit's log,
with each connection named after its service.

---

## Phase 7: Polish & verification

- [X] T043 Update `CLAUDE.md`:
  - **Configuration:** the six bus participants and their generated `rabbitmq-<participant>` connection strings, each read as `rabbitmq`; the admin user is the AppHost's and the operator's only; `BusReplies:SendTimeoutSeconds`; troubleshooting: "a flow that times out after a bus change: look for `access_refused` in the broker log, then check the message type's row in `NexusOps.Contracts/Bus/`".
  - **Repository Structure:** add `NexusOps.Messaging/`.
  - **Solution filter:** the project counts become 13 .NET projects in `.sln` and 12 in `.slnf`.
  - **Current Build State:** a feature 028 entry, with live-drill results filled in from T047.
  - **Configuration → Production bus identities:**
    - each participant's connection string in its own secret;
    - users and permissions from the generated definitions document, RabbitMQ's Messaging Topology Operator, or a managed broker's API;
    - rollout order: users first, then services one at a time, then remove `guest`;
    - rotation by two alternating users per participant.

    This text comes from research D10 (FR-020).
  - **Flagged: Constitution Tensions:** tension 5 gains the bus declaration, *and `AppHost.cs`'s reference to it*, as domain-bound surfaces.
  - **`NexusOps.IntegrationTests`:** the bullet gains the refusal and users tests.

  Do not touch ISSUES.md: the post-merge register branch does that (T049).
- [X] T044 [P] Update `README.md`: Key Design Decisions gains "each service has its own bus identity; only the agent host can request or decide, only the orchestrator can execute". Testing gains the new integration tests. Running locally gains a note that no setup step is new.
- [X] T045 Security sweep. Run `git diff 50f3666 -- . ':!specs'` and `git status`, then check:
  - no password, `amqp://…:…@` with credentials, token or `secrets.json` content in any tracked or new file;
  - `NexusOps.Contracts/Messages/` unchanged (FR-010);
  - no new EF migration;
  - `appsettings*.json` unchanged;
  - every `MapDefaultEndpoints(...)` call, and `NexusOps.ServiceDefaults/Extensions.cs`, unchanged (FR-014);
  - no `.*` permission for any participant in the snapshot.

  Record in `_handoff/028-impl/sweep.md`.
- [X] T046 Full verification, main worktree, nothing else running:
  - `dotnet build NexusOps.deployable.slnf -c Release`, `dotnet test NexusOps.deployable.slnf -c Release`;
  - `dotnet run --project NexusOps.Evaluation -- --validate-only`, and `dotnet build NexusOps.IntegrationTests`;
  - `dotnet test NexusOps.IntegrationTests` with `SSL_CERT_DIR` set as CI does;
  - `npm run typecheck` in `notification-service/`.

  Record the counts.
- [X] T047 Live drill, **after** half, on the integrated branch with the same volumes as T002. Run `_handoff/028-drill/drill-after.sh`, all nine steps of quickstart.md §4 in their "After" column, including step 9 on the request T002 left pending. Then grep `_handoff/028-drill/after-drill.log` and the services' DCP output for passwords, `amqp://` with credentials, `eyJ` and caller names. There must be none.
- [X] T048 Write `specs/028-bus-trust/summary.md`: the before and after table from T002 and T047, the test counts from T046, F0's verdict, any deviation from the plan with its reason, and the residual risk (research D1).
- [X] T049 Draft `_handoff/028-register-followup.md` for the post-merge plain-git register branch, not ISSUES.md itself:
  - SEC-6 → `fixed-in-#NN`, with a fix note and the residual-risk sentence;
  - new SEC-8 (HTTP reads, `medium`);
  - the bus network isolation and TLS entry (`medium`);
  - the `CompensateOrderMutation` target-status entry (`low`, linked to REL-5);
  - QUA-7 gaining the bus declaration;
  - SEC-6's "network policy" bullet closing as deferred.
- [X] T050 Final review: no `TODO`, no debugging leftovers, `NexusOps.ServiceDefaults` unchanged, every task above `[X]`, and the plan's Complexity Tracking still accurate.

---

## Dependencies & Execution Order

### Phase dependencies

- **Phase 1:** T001, T002 and T003 are independent. T004 needs T003.
- **Phase 2:**
  - T005–T007 → T008–T010 (tests first) → T011–T013 → T014;
  - lane A (T015–T020) and lane B (T021–T024) start from T014's patch;
  - T022's mechanism also needs T001;
  - T025 needs A and B merged.
- **Phases 3–5** (US1–US3):
  - their offline tests (T026, T029, T032) need only T014;
  - their real-broker tasks need T025, and run in order T027 → T030 → T033, since they share one file. T034 is separate.
- **Phase 6** (US4):
  - T036 needs lane A;
  - T037–T041 need only T014, plus T019 for the `Program.cs` line;
  - T042 needs nothing.
- **Phase 7:** after all stories. T047 needs T046, and T048 needs T047.

### Story dependencies

US1–US3 are proofs over the same Foundation, and are independent of each other's code. Their
real-broker tasks share `BusRefusalTests.cs`, which is the only ordering between them. US4 is
independent of US1–US3.

### Lanes (herdr, one worktree each; workers never commit or write memory)

| Lane | Worktree | Model, effort | Tasks | Files owned |
|---|---|---|---|---|
| F0 | none: `_handoff/028-f0/` | claude-sonnet-5-5, high | T001 | the scratch AppHost only |
| Live | main | orchestrator | T002, later T025, T028, T031, T035, T046, T047 | none: runs the AppHost, the drill and the Docker tests |
| Foundation | `impl-028-foundation` | claude-sonnet-5-5, high | T003–T014, then T026, T029, T032 | `NexusOps.Messaging/**`, `NexusOps.Contracts/Bus/**`, all `.csproj`/`.sln`/`.slnf` reference edits, `NexusOps.Tests/Bus/{BusDeclarationCoverage,RabbitMqRightsGenerator,DefinitionsDocument,ExecutionRights,HumanAuthorityRights,IsolationRights}Tests.cs`, the snapshot |
| A: hosts | `impl-028-hosts` | claude-sonnet-5-5, medium | T015–T020, T036 | the five `Program.cs` files, `*/Messaging/*Bus.cs`, `NexusOps.Tests/Bus/BusRegistrationMatchTests.cs` |
| B: AppHost | `impl-028-apphost` | claude-sonnet-5-5, high | T021–T024, then T027, T030, T033, T034 (written here, run by Live) | `NexusOps.AppHost/{AppHost,BusIdentity}.cs`, `NexusOps.Tests/Bus/AppHostBusWiringTests.cs`, `NexusOps.IntegrationTests/**` |
| C: replies | `impl-028-replies` | claude-sonnet-5-5, high | T037–T042 | `NexusOps.WorkflowOrchestrator/Messaging/{BusRepliesOptions,BoundedReply}.cs`, both saga files, `NexusOps.Tests/WorkflowOrchestrator/{BusRepliesOptionsValidation,BoundedReply}Tests.cs`, `notification-service/src/amqpConsumer.ts` |
| Docs | main, after integration | orchestrator or claude-sonnet-5-5, medium | T043, T044, T048, T049 | CLAUDE.md, README.md, `summary.md`, the handoff draft |

- Lanes A, B and C start from Foundation's result (T014's patch), as 021 and 025 did. Lane C needs
  only `NexusOps.Contracts` and the orchestrator, and could start earlier, but waits for the patch so
  that every lane shares one base.
- Only the Live lane runs Docker-based tests or the AppHost, one at a time. Lane B writes the
  integration tests but does not run them.
- Lane C's `Program.cs` line (T039) is applied by the orchestrator at integration, after lane A's
  T019.

---

## Parallel Example

```text
# After T014, in parallel worktrees:
Lane A: T015, T016, T017, T018 [P]  → T019 → T020 → T036
Lane B: T021 [P], T023 [P] → T022 → T024 → T027 → T030 → T033, T034 [P]
Lane C: T037 [P], T038 [P] → T039 → T040 → T041; T042 [P]
Foundation (continuing): T026 [P], T029 [P], T032 [P]
# Then Live: merge A+B → T025; merge C (+T039's line) → T028, T031, T035 → T046 → T047
```

---

## Implementation Strategy

### MVP first (US1)

Phases 1–2, then US1. At that point every service connects as itself, and no one but the orchestrator
can make a domain service change data. That closes the spike's highest-ranked threat, and alone
justifies a merge if the rest slipped.

### Incremental delivery

1. US1: execution messages locked.
2. US2: SEC-6 as written: requests and decisions locked.
3. US3: reading, routing and replies locked; no administrators.
4. US4: drift-proof declaration, bounded replies, named connections.
5. Polish: docs, sweep, full verification, the after drill, summary, and the register draft.

## Notes

- **The register.** ISSUES.md is edited only on the post-merge register branch (T049 drafts it), as
  #165 did for 025.
- **Fallback recorded.** If T001 chooses the bind-mount fallback, research.md D6,
  contracts/apphost-provisioning.md and T022–T024 follow it. Record the change in summary.md.
- **Timeouts as symptoms.** A real-broker test that times out instead of failing with `403` almost
  always means a missing grant. Read the broker log before changing any timeout.
