# Contract: Bus Participants and Their Rights

**Covers** FR-001, FR-002 and FR-004 to FR-008, plus SC-001 to SC-003 and SC-007.

**Source of truth.** The declaration in `NexusOps.Contracts/Bus/` (`data-model.md`, MessageRoute).
The generator in `NexusOps.Messaging` turns it into one RabbitMQ permission entry per participant.
Nothing here is typed by hand into the AppHost.

## Guarantees (what the broker enforces)

| # | Guarantee | Enforced by | Verified by |
|---|---|---|---|
| G1 | Only `agent-host` can publish `InvestigateOrderRootCause`, `RequestOrderRefund`, `RequestOrderCancellation`, `ApproveOrderAction`, `RejectOrderAction` | write on those type exchanges is `agent-host`'s alone | generator test; integration refusal test (Approve); drill step 1 |
| G2 | Only `workflow-orchestrator` can publish `ExecuteOrderMutation`, `CompensateOrderMutation`, `ExecuteInventoryRestock`, `notification-requested`, and every internal command, event and finding request | the same, for `workflow-orchestrator` | generator test; integration refusal test (Execute); drill steps 2 and 3 |
| G3 | No route-around | write on `amq.default` is granted to nobody; writing a consumer's endpoint exchange or queue is granted only to its owner; an exchange-to-exchange bind needs write on the destination | generator test (forbidden names); drill step 5 |
| G4 | No reading of another participant's messages | read is granted only on the participant's own endpoints, the type exchanges it consumes, and its own `_bus_` | generator test; drill step 4 |
| G5 | No change to another participant's routing | configure is granted only on names in flows the participant takes part in (research D3) | generator test |
| G6 | Replies only from a requester's responders, and only into that requester's reply endpoint | `<R>_bus_.*` configure and write go only to R's responders, and every bus pins its reply name to `<self>_bus_` | generator test; E5 |
| G7 | No participant is a broker administrator | participant users carry no tags; the admin user is referenced by the AppHost resource only | definitions test; AppHost model test; drill step 7 |

## Accepted limits (documented, not closed)

- **A participant can disrupt its own flows.** Configure on its own names lets it delete them. That
  is a denial of service on a flow it already takes part in, never a forgery. One example: deleting a
  type exchange it consumes removes the bindings until the consumer restarts.
- **A consumer can write into its own endpoint.** OrderService can inject `ExecuteOrderMutation` into
  its own queue, which a compromised OrderService gains nothing from.
- **`agent-host`'s credential can state any identity** (research D1, SEC-6's closing note).
- **The notification service can delete or redeclare `notification-requested`,** because amqplib's
  `assertExchange` is non-passive. That is a denial of notifications only.

## Rights per participant (shape)

`Ns` stands for `NexusOps\.Contracts\.Messages`. Lists are abbreviated; the generator emits the full
anchored alternation.

| User | configure | write | read |
|---|---|---|---|
| `agent-host` | `Ns:` its 5 types; `agent-host_bus_.*` | the same | `agent-host_bus_.*` |
| `workflow-orchestrator` | `Ns:` its 14 published types; `notification-requested`; the types it consumes; its 5 endpoints `OrderActionSagaState`, `OrderInvestigationSagaState`, `OrderActionValidation`, `OrderActionExecution` and `InvestigationFanOut`, each with `_error`/`_skipped`; `workflow-orchestrator_bus_.*`; `agent-host_bus_.*` | the same, minus the consumed-only types | its 5 endpoints; the type exchanges it consumes; `workflow-orchestrator_bus_.*` |
| `order-service` | `Ns:ExecuteOrderMutation\|CompensateOrderMutation\|RequestOrderFinding`; those 3 endpoints, with `_error`/`_skipped`; `order-service_bus_.*`; `workflow-orchestrator_bus_.*` | its endpoints (+ pairs); `order-service_bus_.*`; `workflow-orchestrator_bus_.*` | its endpoints; those 3 type exchanges; `order-service_bus_.*` |
| `inventory-service` | the same shape, for `ExecuteInventoryRestock` and `RequestInventoryFinding` | | |
| `product-service` | the same shape, for `RequestProductFinding` | | |
| `notification-service` | `notification-requested`; `notification-service\.notification-requested` | `notification-service\.notification-requested` | `notification-requested`; `notification-service\.notification-requested` |

The exact strings are generated, and a snapshot of the generator's output is checked into the tests
(`NexusOps.Tests`), so that a review shows any change in rights as a diff.

## Change procedure

When you add a message type, add one declaration row. The coverage test fails until you do, naming
the type. The generator, the definitions document and every participant's rights follow from it,
and the snapshot diff shows the reviewer exactly which participant gained which right.
