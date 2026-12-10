# Data Model: Trust Between Services and the Message Bus (028)

This feature changes **no message contract and no durable record** (FR-010): no field, migration or
table changes. Its data is configuration: who each bus participant is, and what each may do. All of
it derives from one declaration (FR-015).

## BusParticipant

A service that connects to the bus under its own identity.

| Participant (user name) | Service | Code |
|---|---|---|
| `agent-host` | AgentHost | `NexusOps.AgentHost` |
| `workflow-orchestrator` | WorkflowOrchestrator | `NexusOps.WorkflowOrchestrator` |
| `order-service` | OrderService | `NexusOps.OrderService` |
| `inventory-service` | InventoryService | `NexusOps.InventoryService` |
| `product-service` | ProductService | `NexusOps.ProductService` |
| `notification-service` | notification-service | `notification-service/` (TypeScript, amqplib) |

**Rules.**
- The name matches the Aspire resource name. It is the RabbitMQ user name, the connection name
  (`ConnectionName`), the reply-endpoint prefix (`<name>_bus_`), and the suffix of its parameter
  (`rabbitmq-<name>-password`) and connection-string resource (`rabbitmq-<name>`).
- No participant carries a RabbitMQ tag (`administrator`, `management`, `monitoring`, …).
- `NexusOps.IntegrationTests` connects as `agent-host`. It is not a participant of its own.
- `NexusOps.Server` and `NexusOps.Evaluation` don't touch the bus, so they are not participants.

## MessageRoute (the declaration)

One record per message type. It lives in `NexusOps.Contracts/Bus/` (research D5).

| Field | Meaning |
|---|---|
| `MessageType` | the contract type |
| `TrustClass` | `HumanAuthority`, `Execution` or `Internal` |
| `Publisher` | the one participant with write rights on the type's exchange |
| `Consumers` | the endpoint names (each owned by one participant) the type is bound into |
| `Kind` | `Publish` (a fan-out event or command) or `Request` (sent by a request client, so its responders reply to the publisher's reply endpoint) |

The entity name is derived as `[EntityName]` when present, else `Namespace:Type`
(`NexusOps.Contracts.Messages:ApproveOrderAction`). A test checks it against MassTransit's formatter.

**The declaration**, from the spike's Q1 and Q2 tables. "Orch." is `workflow-orchestrator`.

| Message | Class | Publisher | Kind | Consumer endpoint (owner) | Replies from → to |
|---|---|---|---|---|---|
| `InvestigateOrderRootCause` | HumanAuthority | `agent-host` | Request | `OrderInvestigationSagaState` (Orch.) | Orch. → `agent-host_bus_` |
| `RequestOrderRefund` | HumanAuthority | `agent-host` | Request | `OrderActionSagaState` (Orch.) | Orch. → `agent-host_bus_` |
| `RequestOrderCancellation` | HumanAuthority | `agent-host` | Request | `OrderActionSagaState` (Orch.) | Orch. → `agent-host_bus_` |
| `ApproveOrderAction` | HumanAuthority | `agent-host` | Request | `OrderActionSagaState` (Orch.) | Orch. → `agent-host_bus_` |
| `RejectOrderAction` | HumanAuthority | `agent-host` | Request | `OrderActionSagaState` (Orch.) | Orch. → `agent-host_bus_` |
| `ExecuteOrderMutation` | Execution | Orch. | Request | `ExecuteOrderMutation` (`order-service`) | `order-service` → `workflow-orchestrator_bus_` |
| `CompensateOrderMutation` | Execution | Orch. | Request | `CompensateOrderMutation` (`order-service`) | `order-service` → `workflow-orchestrator_bus_` |
| `ExecuteInventoryRestock` | Execution | Orch. | Request | `ExecuteInventoryRestock` (`inventory-service`) | `inventory-service` → `workflow-orchestrator_bus_` |
| `NotificationRequested` (`notification-requested`) | Execution | Orch. | Publish | `notification-service.notification-requested` (`notification-service`) | none |
| `RequestOrderFinding` | Internal | Orch. | Request | `RequestOrderFinding` (`order-service`) | `order-service` → `workflow-orchestrator_bus_` |
| `RequestInventoryFinding` | Internal | Orch. | Request | `RequestInventoryFinding` (`inventory-service`) | `inventory-service` → `workflow-orchestrator_bus_` |
| `RequestProductFinding` | Internal | Orch. | Request | `RequestProductFinding` (`product-service`) | `product-service` → `workflow-orchestrator_bus_` |
| `BeginActionValidation` | Internal | Orch. | Publish | `OrderActionValidation` (Orch.) | none |
| `ActionValidationCompleted` | Internal | Orch. | Publish | `OrderActionSagaState` (Orch.) | none |
| `BeginOrderActionExecution` | Internal | Orch. | Publish | `OrderActionExecution` (Orch.) | none |
| `OrderActionExecutionCompleted` | Internal | Orch. | Publish | `OrderActionSagaState` (Orch.) | none |
| `BeginInvestigationFanOut` | Internal | Orch. | Publish | `InvestigationFanOut` (Orch.) | none |
| `OrderFindingReported` | Internal | Orch. | Publish | `OrderInvestigationSagaState` (Orch.) | none |
| `InventoryFindingReported` | Internal | Orch. | Publish | `OrderInvestigationSagaState` (Orch.) | none |
| `ProductFindingReported` | Internal | Orch. | Publish | `OrderInvestigationSagaState` (Orch.) | none |

**Response types** are sent to a reply endpoint, never published to a type exchange, so they need no
row. They are `OrderActionDecisionResult`, `OrderMutationExecuted`, `OrderMutationCompensated` and
`InventoryRestockExecuted`, plus the findings when sent as replies by the domain services. Their
rights come from the "Replies from → to" column.

**Validation rules** (tests, research D9):
- Every published or requested type in `NexusOps.Contracts.Messages` has exactly one row. Every row
  has exactly one publisher.
- Every consumer endpoint in a row exists in its owner's bus registration, and every consumer or
  saga registered in a host appears in a row.
- Endpoint names equal what `DefaultEndpointNameFormatter` produces for the registered consumer, or
  the name given to the manual `ReceiveEndpoint` (`OrderActionSagaState`,
  `OrderInvestigationSagaState`).
- `notification-service`'s exchange and queue names equal the constants in
  `notification-service/src/amqpConsumer.ts`.

## ParticipantRights (generated)

Each participant gets one permission entry on vhost `/`, generated from the declaration by the rules
in research D3:

| Field | Built from |
|---|---|
| `configure` | the type exchanges it publishes or consumes; its endpoints, with their `_error` and `_skipped` pairs; `<self>_bus_.*`; and `<requester>_bus_.*` for each participant it replies to |
| `write` | the type exchanges it publishes; its endpoints and their `_error`/`_skipped`; `<self>_bus_.*`; `<requester>_bus_.*` |
| `read` | its endpoints; the type exchanges it consumes; `<self>_bus_.*` |

Each is a single anchored regex, `^(name1|name2|…)$`, with literal names escaped.
`notification-service`'s names are its literal exchange and queue. A participant with nothing in a
column gets `^$`.

## DefinitionsDocument (generated at AppHost run time)

The RabbitMQ definitions JSON the broker loads at boot (research D6):

| Section | Content |
|---|---|
| `users` | Aspire's admin user (`UserNameReference`, which resolves to `guest`, and `PasswordParameter`; tag `administrator`, permissions `.*`), plus one user per participant (plaintext `password`, tags `""`) |
| `vhosts` | `/` |
| `permissions` | admin `.* .* .*`; one ParticipantRights entry per participant |

It is never written to a tracked file: the AppHost resolves the passwords from generated parameters
when the container is created. A `conf.d` snippet sets `load_definitions` to its path.

## Aspire resources added (per participant)

| Resource | Form |
|---|---|
| `rabbitmq-<participant>-password` | secret parameter, generated (`Special = false`), persisted to the AppHost's user secrets |
| `rabbitmq-<participant>` | connection string, `amqp://<participant>:{password}@{rabbitmq host}:{port}` |
| Project reference | `WithReference(rabbitmq-<participant>, connectionName: "rabbitmq")` replaces `WithReference(rabbitmq)`, and `WaitFor(rabbitmq)` stays |

## BusRepliesOptions (WorkflowOrchestrator)

| Key | Default | Valid | Notes |
|---|---|---|---|
| `BusReplies:SendTimeoutSeconds` | `5` | `1`–`60` | It bounds every saga reply (FR-011). It is validated at startup (`ValidateOnStart`), and a bad value names the key. Env form: `BusReplies__SendTimeoutSeconds`. |

## State transitions

None change. A dropped reply (`bus.reply_dropped`) affects only the requester, which already times
out. The saga's state, its durable row and its outbox publishes are committed as before.
