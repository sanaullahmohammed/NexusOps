# Contract: Bounded Replies, Refusal Visibility and Health

**Covers** FR-003 and FR-011 to FR-014, plus SC-005 and SC-006. Research D7 and D8.

## Bounded saga replies

- **Scope.** Every reply the two sagas send:
  - `OrderActionSaga`: the request result at `:164`, the execution outcome to the approver at `:268`,
    and the decision responses at `:204`, `:213`, `:250` and `:315`;
  - `OrderInvestigationSaga`: the investigation result at `:139`.
- **Mechanism.** Each reply goes through `BoundedReply`: `GetSendEndpoint(address)`, then `Send` with
  the request's `RequestId`, under a token linked to the consume context and cancelled after
  `BusReplies:SendTimeoutSeconds`.
  - A send that completes: unchanged, and the requester correlates the response as today.
  - A send that times out: log `bus.reply_dropped` and return normally. The consume completes, the
    saga's state and outbox publishes commit, and the endpoint takes its next message.
  - Any other exception: unchanged. It propagates, with MassTransit's retry and error queue.

**Log event.**
- `bus.reply_dropped`, level Warning.
- Fields: `Reference` (the saga's correlation id), `Destination` (the reply exchange name, which holds
  no identity), `TimeoutSeconds`.
- It never logs requester or decider identities.

**Option.** `BusReplies:SendTimeoutSeconds`: default `5`, valid `1`–`60`, `ValidateOnStart`. An invalid
value stops the orchestrator and names the key.

## Refusal visibility (FR-012, FR-013)

| Where | What appears | Source |
|---|---|---|
| Broker log | `access_refused: <operation> access to <resource> in vhost '/' refused for user '<participant>'` | RabbitMQ, unchanged |
| The refused .NET service | `S-FAULT … ACCESS_REFUSED …` on each retry | MassTransit, unchanged |
| notification-service | its existing connection-error log, then a reconnect with backoff | unchanged |
| A caller of `/approve` or `/reject` | `504`, as today for a workflow that does not answer | AgentHost's existing `RequestTimeoutException` mapping |
| A chat tool call | the tool's existing timeout text | unchanged |

**Connection names.**
- Each .NET participant's connection carries its participant name, set by the shared bus helper.
- notification-service passes `clientProperties.connection_name = "notification-service"` to
  `amqp.connect`.
- The broker log and the management UI's connection list then name the service as well as the user.

**Troubleshooting** (CLAUDE.md, Configuration). A missing grant shows up as a timeout, not as an
error. Look for `access_refused` in the broker log, and check the declaration row for the message
type.

## Health (FR-014)

| Participant | A refused receive endpoint | `/health` |
|---|---|---|
| workflow-orchestrator | the bus check is `Unhealthy` | **unready**, as today, because it includes the bus in readiness |
| order-, inventory-, product-service | the bus check is `Unhealthy` | **unchanged (ready)**. They exclude the bus from readiness by design, so that a bus fault does not take their HTTP reads offline. The refusal is visible in the logs and the broker. |
| agent-host | no receive endpoints | unchanged |
| notification-service | its `/health` reflects AMQP connectivity, as today | unchanged |

A refused **publish** leaves every bus check `Healthy` (E3). No synthetic publish probe is added
(research D7).
