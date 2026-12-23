# Contract: Failed Messages Are Set Aside

A message that fails after its retries goes to its endpoint's `_error` queue. It does not loop, and
it does not stop the endpoint (research.md D8; spec FR-013 and FR-016, SC-009).

## Rights (`NexusOps.Messaging/BusTopology/RightsGenerator.cs`)

**The rule.** For every consumer endpoint whose owner is a MassTransit participant, the owner gets
configure, write **and read** on its own `<endpoint>_error` and `<endpoint>_skipped`. Raw clients
(`!RawClients.Contains(owner)`) are excluded. Read is the only new right.

**Why.** MassTransit's error transport binds `<endpoint>_error` (the queue) to `<endpoint>_error`
(the exchange), and RabbitMQ allows a bind only with read on the source exchange. A permission
regex matches by name, whatever the resource type, so the owner may now also read its own
`_error` and `_skipped` queues.

**Who gains it:**

| Participant | Gains it | Why |
|---|---|---|
| workflow-orchestrator | yes | owns its consumer endpoints |
| order-service | yes | owns its consumer endpoints |
| inventory-service | yes | owns its consumer endpoints |
| product-service | yes | owns its consumer endpoints |
| agent-host | no | owns no consumer endpoint |
| notification-service | no | it is a raw client |

No participant gains a right on another participant's names, and no type exchange gains a new
reader or writer (FR-016). The read grant goes to the broker definitions before any orchestrator
runs with `PublishFaults = false` (plan, Rolling upgrade).

## The orchestrator's receive endpoints (`WorkflowOrchestratorBus.cs`)

`PublishFaults = false` is set on every receive endpoint:
- the endpoints `ConfigureEndpoints` creates, through
  `x.AddConfigureEndpointsCallback((context, name, e) => e.PublishFaults = false)` inside
  `AddMassTransit`. Today these are `OrderActionExecution`, `OrderActionValidation` and
  `InvestigationFanOut`, and any added later;
- the two manual endpoints, explicitly, because the callback does not reach them:
  `OrderActionSagaState` and `OrderInvestigationSagaState`.

**Unchanged:**
- the retry policy: 5 attempts per message;
- faults to requesters: a request's fault is still sent to its response or fault address, because
  `PublishFaults` applies only when neither is present;
- the EF outbox.

## The domain services' receive endpoints (`OrderServiceBus.cs`, `InventoryServiceBus.cs`, `ProductServiceBus.cs`)

The same `PublishFaults = false`, through the same callback, on every endpoint `ConfigureEndpoints`
creates. Amended after F0 (T001, question 6, `_handoff/030-f0/verdict.md`). The domain services consume
only requests, but a message that cannot be deserialised never reaches a consumer, and MassTransit then
publishes a `ReceiveFault` whatever the sender intended. Under 028's rights that publish is refused
(`configure access to exchange 'MassTransit:ReceiveFault' … refused for user 'order-service'`), and the
message is redelivered about every 26 s and never set aside, while healthy requests behind it time
out. With the setting it goes to `<endpoint>_error` with no refusal. Request faults still reach their
callers, because a request carries a response address. Verified for order-service; inventory-service and
product-service share the same pipeline and the same missing grant.

The only thing that stops is the publishing of `Fault<T>` events, which nothing consumes.

## What the broker shows

| Case | Before (master `418c036`) | After |
|---|---|---|
| a published message fails after its retries | `access_refused: configure access to exchange 'MassTransit:Fault--<type>--'`, about every 20 s. The message stays in its queue, and the endpoint consumes for only 1–2 s of each cycle. | the message is in `<endpoint>_error`, with no `access_refused` |
| a request fails after its retries | the caller gets its fault, but the move to `_error` is refused (`read access to exchange '<endpoint>_error'`), so the request is redelivered until its time-to-live expires | the caller gets its fault within about a second; the message is in `<endpoint>_error` |
| healthy messages on the same endpoint | processed again every cycle, because their acks die with the channel | processed once |

## Tests that pin it

- `NexusOps.Tests/Bus/RabbitMqRightsGeneratorTests.cs`, and the reviewed snapshot
  `Snapshots/rabbitmq-rights.txt`: the `read:` lines of the four owners gain their `_error` and
  `_skipped` names.
- `NexusOps.Tests/Bus/IsolationRightsTests.cs`: its candidates include the `_error` and `_skipped`
  names (`:53` drops them today). Each must be readable by its owner and refused for everyone else.
- `ExecutionRightsTests`, `HumanAuthorityRightsTests` and `DefinitionsDocumentTests`: unchanged, and
  re-run.
- A new offline test: the orchestrator's registration includes the endpoint callback, and it sets
  `PublishFaults = false`; both manual endpoints set it too.
- `NexusOps.IntegrationTests/MutationLegIntegrityTests.cs` (real broker):
  - a poisoned message is set aside in `_error` while another approval executes once;
  - a failing request's fault reaches its caller in under 5 s;
  - neither case produces any `access_refused`.
