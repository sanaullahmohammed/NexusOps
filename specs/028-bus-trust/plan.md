# Implementation Plan: Trust Between Services and the Message Bus

**Branch**: `028-bus-trust` | **Date**: 2026-12-10 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/028-bus-trust/spec.md`, clarified 2026-12-10.

## Summary

This closes ISSUES.md SEC-6. Today every service connects to RabbitMQ as one administrator. After this
feature, each of the six bus participants connects as its own user, with least-privilege rights
generated from one declaration of who publishes and who consumes each message type
([research.md](research.md) D1–D12):

1. **One declaration, generated rights (D2, D3, D5).**
   - Each message type gets one row in `NexusOps.Contracts/Bus/`: its trust class, its single
     publisher and its consumer endpoints.
   - A generic generator in the new `NexusOps.Messaging` library turns the declaration into
     anchored configure, write and read regexes, and into a RabbitMQ definitions document.
   - Only `agent-host` writes the five human-authority types. Only `workflow-orchestrator` writes the
     execution, compensation, restock and notification types, and every internal one.
   - No participant is an administrator.
2. **Pinned reply endpoints (D4).**
   - A shared bus helper names each process's reply endpoint `<participant>_bus_…` and its
     connection `<participant>`.
   - Responders get rights only on their requesters' reply endpoints, so replies cannot be forged
     across participants.
3. **AppHost provisioning (D6).**
   - One generated, persisted password parameter and one `rabbitmq-<participant>` connection string
     per participant. Each is referenced as `rabbitmq`, so no service reads its credential
     differently.
   - The broker loads the generated definitions through `WithContainerFiles`, including Aspire's
     admin user, which no service references any more.
   - The provisioning is verified first, with a bind-mount fallback.
4. **Bounded saga replies (D8).** Every saga reply is sent under `BusReplies:SendTimeoutSeconds`
   (default 5). An undeliverable reply is logged as `bus.reply_dropped` and dropped. It no longer pins
   a consumer until shutdown.
5. **Tests (D9).**
   - Offline:
     - coverage, so that every type has exactly one publisher;
     - registration match against each host's extracted `Add<Participant>Bus`;
     - generator regexes with a reviewed snapshot;
     - the definitions document;
     - the AppHost wiring;
     - `BoundedReply`.
   - On the real broker, push to master only:
     - the existing scenarios under `agent-host` credentials;
     - a raw-publish refusal test;
     - a check that every user exists.
6. **Docs and register.**
   - CLAUDE.md: Configuration, troubleshooting, and the build-state entry.
   - ISSUES.md is **not** edited in this feature's PR. As 025 did with #165, a plain-git register
     branch after the merge marks SEC-6 `fixed-in-#NN` with its residual-risk note. It also adds SEC-8
     (HTTP reads, `medium`), bus network isolation and TLS (`medium`), and the compensation command's
     target status (`low`), and adds the declaration to QUA-7. CLAUDE.md's tension 5 gains the
     declaration in this PR.
   - A before-and-after live drill (quickstart.md §4).

No message contract, durable record or consumer behaviour changes (FR-010).

## Technical Context

**Language/Version**: C# 14 / .NET 10, plus TypeScript (Node 24) for one connection-name line in
notification-service.

**Primary Dependencies**:
- MassTransit 8.5.12 and `MassTransit.RabbitMQ`, unchanged, now also referenced by the new
  `NexusOps.Messaging`;
- Aspire 13.6.5: `Aspire.Hosting.RabbitMQ`, plus `AddParameter`, `AddConnectionString` and
  `WithContainerFiles` from `Aspire.Hosting`;
- RabbitMQ 4.3 (`rabbitmq:4.3-management`, Aspire's tag);
- `RabbitMQ.Client` 7.2.2, already transitive, used directly only by the integration tests.

**Storage**:
- PostgreSQL saga and outbox tables: unchanged.
- The definitions document is generated at run time and never written to a tracked file.
- Generated passwords persist in the AppHost's user secrets.

**Testing**:
- `NexusOps.Tests` (xUnit, MassTransit in-memory harness, and the AppHost's bus wiring applied to a
  bare `DistributedApplication.CreateBuilder()` that is never built or started; T001 checks that
  this runs offline), offline and credential-free;
- `NexusOps.IntegrationTests` (`Aspire.Hosting.Testing`, real RabbitMQ and Postgres), push to master
  only.

**Target Platform**: Local Aspire on Linux, macOS or Windows with Docker; CI on GitHub Actions.
Production (Kubernetes, managed brokers) is documented only.

**Project Type**: A distributed .NET service set orchestrated by Aspire.

**Performance Goals**: No new targets. Message latency is unchanged, because the broker checks
permissions in memory. A dropped reply costs at most `SendTimeoutSeconds`.

**Constraints**:
- No service code change for credentials: every service still reads `ConnectionStrings:rabbitmq`.
- No contract or migration change.
- CI stays credential-free.
- No manual local step.
- Agents never read `secrets.json` or user secrets, and never run `dotnet user-secrets` or
  `dotnet user-jwts` against repository projects.

**Scale/Scope**:
- 6 participants and 20 declared message types (5 human-authority, 4 execution, 11 internal), plus 4
  response types.
- 5 .NET host registrations extracted.
- About 12 new test classes. The spike sized the feature medium-large.

No NEEDS CLARIFICATION remains. The three unverified Aspire behaviours (D6) are a verify-first
Foundation task with a defined fallback, not open questions.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

- [x] **I. Cognition/Durability boundary.** No prompt, tool or workflow decision moves. The
  orchestrator gains no identity configuration, because forwarding JWTs was rejected (D1).
  `BoundedReply` changes how a reply is delivered, not what the saga decides.
- [x] **II. Curated tool boundaries.** Unaffected: no tool and no schema changes.
- [x] **III. Approval-gated side effects.** Strengthened. "No domain service MUST accept a mutation
  command directly from Agent Host. All mutations MUST arrive via AMQP from a saga"
  (`constitution.md:53-54`) becomes broker-enforced. Today it holds only by convention, and E1
  showed it broken (D2).
- [x] **IV. Message-driven service integration.** The same exchanges, queues, bindings, durable
  entities, outbox, retry and dead-letter queues. The rights grant every name MassTransit declares,
  including `_error` and `_skipped` (D3). The existing integration scenarios are the regression proof.
- [x] **V. Domain pluggability.** The declaration names e-commerce types, so it is domain-bound. It
  sits beside the contracts, not in `AppHost.cs`, and the generator and the bus helper are generic
  (D5). `AppHost.cs` names no message type, but it does reference `BusParticipant` and
  `BusDeclaration`, so a new domain pack would change what the AppHost feeds the generator. Against
  Principle V's "MUST NOT require changes to AppHost", this is one more domain-bound AppHost surface.
  It falls inside **open tension 5**: the AppHost already wires the e-commerce services by name. It
  is recorded in tension 5 (T043), not resolved, because resolving tension 5 is a governance
  decision outside this feature.
- [x] **VI. Observability first.** Connection names identify each participant at the broker. Refusals
  are logged by the broker and MassTransit. A dropped reply logs `bus.reply_dropped`. Health
  semantics are unchanged (FR-014), and every resource keeps its Aspire health check.

**Tech Stack.** MassTransit and RabbitMQ are kept as mandated. A new library project is not a stack
change. `RabbitMQ.Client` is already in the graph and is used directly only in tests.

**Development Workflow.** Branch `028-bus-trust` was created with `/speckit-git-feature`.

**Post-design re-check (after Phase 1):** all six gates still pass. The design adds:
- one library project;
- one declaration folder in Contracts;
- per-participant parameters and connection strings in the AppHost;
- one option and one helper in the orchestrator;
- one connection-name property in notification-service.

Nothing crosses a boundary in a new direction.

## Project Structure

### Documentation (this feature)

```text
specs/028-bus-trust/
├── spec.md
├── plan.md                 # this file
├── research.md             # D1–D12, from the bus028 spike
├── data-model.md           # participants, the declaration, generated rights, definitions
├── quickstart.md           # local setup, test map, live drill
├── contracts/
│   ├── bus-rights.md
│   ├── apphost-provisioning.md
│   └── replies-and-observability.md
├── checklists/requirements.md
└── tasks.md                # /speckit-tasks
```

### Source code (repository root)

```text
NexusOps.Contracts/Bus/                   # NEW: BusParticipants, MessageRoute declaration, TrustClass (data only)
NexusOps.Messaging/                       # NEW library (+ .gitignore, sln, slnf)
├── BusTopology/RightsGenerator.cs        # declaration → configure/write/read regexes
├── BusTopology/DefinitionsDocument.cs    # → RabbitMQ definitions JSON (admin + participants + vhost)
└── NexusOpsBusExtensions.cs              # Host(conn), ConnectionName(participant), pinned <participant>_bus_ endpoint
NexusOps.AppHost/AppHost.cs               # parameters, connection strings, WithContainerFiles, per-project WithReference(cs, "rabbitmq")
NexusOps.AppHost/NexusOps.AppHost.csproj  # Contracts + Messaging as IsAspireProjectResource="false"
NexusOps.AgentHost/Program.cs             # → AddAgentHostBus(...) (extracted, same calls)
NexusOps.WorkflowOrchestrator/Program.cs  # → AddWorkflowOrchestratorBus(...); BusRepliesOptions + validator
NexusOps.WorkflowOrchestrator/Messaging/BoundedReply.cs   # NEW
NexusOps.WorkflowOrchestrator/OrderAction/OrderActionSaga.cs           # 6 reply sites → BoundedReply
NexusOps.WorkflowOrchestrator/OrderInvestigation/OrderInvestigationSaga.cs  # 1 reply site → BoundedReply
NexusOps.{Order,Inventory,Product}Service/Program.cs      # → Add<Service>Bus(...) (extracted)
notification-service/src/amqpConsumer.ts  # clientProperties.connection_name
NexusOps.Tests/Bus/…                      # coverage, registration match, generator (+ snapshot), definitions, AppHost wiring, BoundedReply, options
NexusOps.IntegrationTests/WorkflowOrchestratorFixture.cs  # rabbitmq-agent-host + pinned bus name
NexusOps.IntegrationTests/BusRefusalTests.cs, BusUsersExistTests.cs     # NEW
CLAUDE.md, ISSUES.md                      # docs and register (Docs stream)
```

**Structure decision.** A new library, `NexusOps.Messaging`, holds the generic generator and the bus
helper. Placing them elsewhere doesn't work:
- `NexusOps.Contracts` references only `MassTransit.Abstractions`, and should stay a contracts
  library.
- `NexusOps.ServiceDefaults` is also used by `NexusOps.Server`, which has no bus.

The new project follows the repository's convention: a per-project `.gitignore`, and entries in
`NexusOps.sln` and `NexusOps.deployable.slnf`.

## Design notes

- **One registration method per host.** Each host's `AddMassTransit` body moves, call for call, into
  `Add<Participant>Bus(IServiceCollection, IConfiguration)`. `Program.cs` calls that method, and so
  does `BusRegistrationMatchTests`, so the test cannot drift from production. The move is mechanical
  and changes no behaviour. In the orchestrator, the outbox endpoints and their `Exclude<…>` filters
  move with it.
- **The helper applies to every bus, the fixture's included.** It sets `Host(new Uri(conn), h =>
  h.ConnectionName(participant))` and `OverrideDefaultBusEndpointQueueName`. If one participant were
  left unpinned, its responders' grants would no longer match, and its requests would time out. That
  is caught by the integration scenarios, or by the coverage test if the participant has no row.
- **Deploy order.** In production, users and permissions go first (the admin stays). Then services
  move to their own credentials one at a time, and `guest` goes last (D10). Locally, Aspire starts
  everything together.
- **Pending work across the switch.** Rows stored before the switch keep reply addresses in the old
  `<machine>_<process>_bus_` form. A reply to one is dropped within the bound and logged
  (`bus.reply_dropped`). The action's outcome is still recorded, and the requester has already timed
  out, so it can query or retry as today.
- **What stays as it is.** The domain consumers do not check the sender, because the broker does.
  `CompensateOrderMutation` still accepts any status, which is the new `low` entry (D11).

## Work streams (input to `/speckit-tasks`)

| Stream | Content | Depends on |
|---|---|---|
| F0. Verify provisioning | Prove D6's three unknowns in a scratch AppHost under `_handoff/` (never the repository's AppHost user secrets): does a `WithContainerFiles` callback resolve parameter values; does it re-run when the container is recreated; does the connection-string host and port work for the services. Choose `WithContainerFiles` or the bind-mount fallback | none |
| Foundation | `NexusOps.Messaging` project; `NexusOps.Contracts/Bus/` declaration; generator, definitions document and bus helper; coverage, generator and definitions tests | F0's verdict, for the definitions placement only |
| A. Host registrations [P] | Extract `Add<Participant>Bus` in the five hosts, using the helper; registration-match tests; existing tests green | Foundation |
| B. AppHost wiring [P] | parameters, connection strings, definitions in the container, per-project references, the Contracts and Messaging references; AppHost wiring test | Foundation, F0 |
| C. Bounded replies [P] | `BusRepliesOptions` and validator; `BoundedReply`; the 7 reply sites; tests | none (orchestrator only); merges with A's `Program.cs` edit |
| D. notification-service [P] | `connection_name`; `npm run typecheck` | none |
| E. Integration tests | fixture on `rabbitmq-agent-host` with the helper; `BusRefusalTests`; `BusUsersExistTests`; run the suite | A, B |
| Docs | CLAUDE.md (Configuration: participants, `BusReplies`, troubleshooting; Current Build State; Running the Application); README; tension 5's list of domain-bound surfaces. ISSUES.md waits for the post-merge register branch | A–E final |
| Live drill | **before** on master `50f3666`, any time, on the same volumes; **after** once A–E are integrated | A–E |

Streams A and C both change `NexusOps.WorkflowOrchestrator/Program.cs`. C's change is limited to
registering the options, and must be owned by one lane: tasks.md decides which. Otherwise A, B, C and
D touch disjoint files after Foundation.

## Complexity Tracking

No constitution gate is violated. One addition is recorded for visibility, not as a violation:

| Addition | Why needed | Simpler alternative rejected because |
|---|---|---|
| New `NexusOps.Messaging` library | The generic generator and the bus helper need `MassTransit.RabbitMQ`, and are shared by five hosts, the AppHost and both test projects | Contracts would gain a transport dependency, ServiceDefaults would put MassTransit into `NexusOps.Server`, and copying the helper into five hosts would let the reply-name pin drift |
