<!--
SYNC IMPACT REPORT
==================
Version change: 2.1.0 → 2.1.1 (PATCH: the client named in one row of Tech Stack Constraints)
Motivation: the agent moved from Chat Completions to the Responses API (feature 037, research D12),
  because newer models refuse tools together with reasoning on Chat Completions. Azure.AI.OpenAI 2.1.0
  has no client for that API, so the row can no longer name AzureOpenAIClient. The provider stays Azure
  AI Foundry, and no principle changes, so the bump is PATCH. The maintainer approved the wording on
  2026-12-24.
Modified principles: none
Modified sections:
  - Tech Stack Constraints: Model Provider, "AzureOpenAIClient" → "Responses API, OpenAI SDK"
Added sections: none
Removed sections: none
Templates:
  - .specify/templates/plan-template.md ✅ No change required
  - .specify/templates/spec-template.md ✅ No change required
  - .specify/templates/tasks-template.md ✅ No change required
Runtime guidance:
  - CLAUDE.md ✅ constitution version, tech stack, AgentHost's client
  - README.md ✅ endpoint and reasoning effort
  - ISSUES.md ⚠ four mentions of AzureOpenAIClient, updated on the register branch after feature 037
Deferred TODOs: none
Earlier versions: 2.1.0 (2026-12-23), Principle III gains one exception; 2.0.0 (2026-12-23), Principle V
  redefined as Domain Isolation; 1.0.0 (2026-05-28), initial ratification
-->

# NexusOps Constitution

## Core Principles

### I. Separation of Concerns: Cognition vs. Durability

The AI agent (Agent Host) owns reasoning, tool selection, and natural language understanding.
MassTransit (Workflow Orchestrator) owns durable execution, retry, failure recovery, and compensation.
These responsibilities MUST NEVER cross:

- Agent Host MUST NOT contain saga state machines or workflow coordination logic.
- Workflow Orchestrator MUST NOT contain LLM calls, prompt engineering, or tool definitions.
- The boundary between them is the message bus. The agent publishes commands; it does not call
  the orchestrator directly.

### II. Curated Tool Boundaries

The agent MUST interact with the domain exclusively through curated, high-level tool definitions.
Raw HTTP proxy tools (e.g., a generic `GET /orders` passthrough) are prohibited.

- Tool definitions MUST be owned by the `NexusOps.Contracts` package.
- Tool names MUST express intent at the domain level (e.g., `investigate_order_anomaly`,
  not `get_order_by_id`).
- Each tool MUST map unambiguously to either the Direct path (single-service HTTP read) or
  the Saga path (multi-service or state-mutating workflow).
- Adding a new domain capability MUST start with a tool definition in Contracts, not a service endpoint.

### III. Approval-Gated Side Effects

Any operation that mutates real-world state (refunds, cancellations, order modifications,
notifications) MUST route through `OrderActionSaga` with a human approval gate.

- The agent MUST inform the user that the request is pending approval — never claim the action
  was completed autonomously.
- Read-only operations (Direct path) are exempt from approval gating.
- No domain service MUST accept a mutation command directly from Agent Host. All mutations
  MUST arrive via AMQP from a saga.
- Exception: a notification that only reports that a requested action ended without being executed,
  such as an expired one, needs no human approval. Every other notification MUST follow a human
  decision on its action.

### IV. Message-Driven Service Integration

All communication between the Workflow Orchestrator and domain services MUST use AMQP (RabbitMQ
via MassTransit). Direct HTTP calls from saga code to domain services are prohibited.

- Domain services MUST expose MassTransit consumers for saga-dispatched commands.
- Full delivery guarantees, retry policies, and dead-letter handling MUST be configured on
  all saga-to-service queues.
- The Notification Service (Node.js) MUST interoperate with MassTransit's wire protocol (AMQP)
  to remain part of the same message fabric.

### V. Domain Isolation

The orchestration core is `NexusOps.AppHost`, `NexusOps.AgentHost` and
`NexusOps.WorkflowOrchestrator`. It carries one domain, E-Commerce Operations, and only in its
**composition layer**. All other code in the core MUST be domain-agnostic: it MUST NOT name a domain
concept, such as an order, a SKU or a refund.

- The composition layer is:
  - in AppHost, `AppHost.cs` and the project references;
  - in AgentHost, `Program.cs`, the bus registration, the tool classes and their registration, the
    approval endpoints, and the agent instructions;
  - in WorkflowOrchestrator, `Program.cs`, the bus registration, and the saga folders with their
    migrations.
- The shared libraries `NexusOps.Messaging` and `NexusOps.ServiceDefaults` MUST be domain-agnostic.
- Service implementations, message contracts, seed data and evaluation cases MUST live outside the
  core.
- Adding or replacing a domain MAY change the composition layer. It MUST NOT require changes to any
  other code in the core, or to those shared libraries.

**Rationale**: a domain that plugs in without core changes needs its tools, instructions, approval
endpoints and sagas supplied from outside the core. That seam was never built, and it only pays off
with a second domain. This principle protects what is already reusable (authentication, sessions,
guardrails, bus wiring) and keeps domain code where a reader expects it. Revisit it before adding a
second domain.

### VI. Observability First

Every service MUST emit structured telemetry. Observability is not optional.

- All .NET services MUST call `AddServiceDefaults()` (from `NexusOps.ServiceDefaults`) on startup.
  This wires OpenTelemetry traces, metrics, structured logging, and health checks.
- Every service MUST expose a `/health` HTTP health check endpoint.
- No service ships without health checks registered in Aspire AppHost via `WithHttpHealthCheck`.
- The Node.js Notification Service MUST emit structured JSON logs compatible with the
  Aspire telemetry pipeline.

## Tech Stack Constraints

The following technology choices are fixed for the orchestration core and MUST NOT be substituted
without a constitution amendment:

| Concern | Mandated Technology |
|---|---|
| AI Reasoning | Microsoft Agent Framework (`Microsoft.Agents.AI`) |
| Model Provider | Azure AI Foundry (Responses API, OpenAI SDK) |
| App Orchestration | .NET Aspire |
| Durable Orchestration | MassTransit + RabbitMQ |
| Saga Persistence | PostgreSQL via Entity Framework Core |
| Agent Host / Services | ASP.NET Core Minimal APIs |
| Notification Service | Node.js + TypeScript + amqplib |
| Frontend | React 19 + Vite + TypeScript |
| Observability | OpenTelemetry (via Aspire ServiceDefaults) |

Domain code MAY introduce additional libraries provided they do not conflict with the above.

## Development Workflow

- Features MUST be developed on a dedicated branch created via `/speckit-git-feature`.
- Every feature MUST pass through the full spec-kit workflow:
  `specify → clarify → plan → tasks → implement → analyze → checklist`.
- The **Constitution Check** in `plan.md` MUST be completed before Phase 0 research begins
  and re-validated after Phase 1 design. The gates are:
  - [ ] Does the feature respect the Cognition/Durability boundary (Principle I)?
  - [ ] Are all new domain capabilities expressed as curated tool definitions (Principle II)?
  - [ ] Do any mutations route through an approval-gated saga (Principle III)?
  - [ ] Does saga-to-service communication use AMQP only (Principle IV)?
  - [ ] Does domain code in the core stay in the composition layer (Principle V)?
  - [ ] Are health checks and OTEL wired for any new service (Principle VI)?
- Commit messages MUST follow Conventional Commits (`type(scope): description`).
- Branch names MUST follow the spec-kit sequential numbering convention (`###-short-name`).

## Governance

This constitution supersedes all other project practices. When a practice conflicts with a
stated principle, the constitution governs.

**Amendments**:
- MAJOR bump: backward-incompatible removal or redefinition of a principle.
- MINOR bump: new principle or section added, or materially expanded guidance.
- PATCH bump: clarification, wording, or non-semantic refinement.
- All amendments MUST document the motivation and update `Last Amended` date.

**Compliance**:
- Every PR plan MUST include a completed Constitution Check (see Development Workflow above).
- Complexity that violates a principle MUST be justified in the plan's Complexity Tracking table.
- The constitution is the authoritative runtime guidance file referenced by `CLAUDE.md`.

**Version**: 2.1.1 | **Ratified**: 2026-05-28 | **Last Amended**: 2026-12-24
