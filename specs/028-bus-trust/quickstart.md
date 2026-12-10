# Quickstart: Trust Between Services and the Message Bus

**Feature**: [spec.md](spec.md) | **Plan**: [plan.md](plan.md) | **Contracts**: [contracts/](contracts/)

## 1. Local setup: nothing new

```bash
dotnet run --project NexusOps.AppHost
```

- **The first run after the upgrade generates one bus password per participant.** They are persisted
  in the AppHost's user secrets, beside `rabbitmq-password`, and loaded by the broker at boot. No
  developer step, and no tracked file, holds them.
- **Each service still reads `ConnectionStrings:rabbitmq`.** The value now carries its own user.
- **The broker's admin user is unchanged, and no service holds it.** Use it for the RabbitMQ
  management UI: it is the `rabbitmq` resource's user and password in the Aspire dashboard.
- **On an existing broker volume, the old `guest` user survives.** No service references it.
- **Agents never read `secrets.json`.** The drill below takes credentials from a running service's
  process environment, into shell variables that are never printed.

**When a flow times out after a change to the bus code**, look in the broker log for
`access_refused`. It names the user, the operation and the resource. Then check that message type's
row in `NexusOps.Contracts/Bus/` ([contracts/bus-rights.md](contracts/bus-rights.md)).

## 2. Adding a message type

1. Add the record to `NexusOps.Contracts/Messages/`.
2. Add one declaration row: its trust class, publisher and consumer endpoints.
3. Run `dotnet test NexusOps.deployable.slnf`.
   - The coverage test names any type with no row, or with more than one publisher.
   - The registration test names any consumer or request client that disagrees with the declaration.
   - The rights snapshot test shows the new rights as a diff. Update the snapshot once you've
     reviewed it.

## 3. Test map

| Test | Project | Proves | FR / SC |
|---|---|---|---|
| `BusDeclarationCoverageTests` | NexusOps.Tests | every published or requested type has exactly one publisher; endpoint and entity names match MassTransit's formatters | FR-004, FR-015, SC-007 |
| `BusRegistrationMatchTests` | NexusOps.Tests | each host's `Add<Participant>Bus` registers exactly the declared consumers, endpoints and request clients | FR-015 |
| `RabbitMqRightsGeneratorTests` | NexusOps.Tests | each participant's regexes match its own names and refuse the forbidden ones (`amq.default`, other endpoints, other types, other `_bus_`); snapshot of the full output | FR-004 to FR-008, SC-001, SC-002 |
| `DefinitionsDocumentTests` | NexusOps.Tests | the JSON parses; it has the admin user (`administrator`) and vhost `/`; participants are untagged; one permission entry each | FR-002, SC-003 |
| `AppHostBusWiringTests` | NexusOps.Tests | each project references only `rabbitmq-<self>` as `rabbitmq`; none references `rabbitmq` | FR-001, FR-002 |
| `BusRepliesOptionsValidationTests` | NexusOps.Tests | bad `BusReplies:SendTimeoutSeconds` stops startup, naming the key | FR-011 |
| `BoundedReplyTests` | NexusOps.Tests | a never-completing reply is dropped within the bound, logs `bus.reply_dropped`, and the saga commits and takes the next message; a normal reply still correlates | FR-011, SC-006 |
| Existing saga tests | NexusOps.Tests | unchanged behaviour through the extracted registrations | FR-009 |
| Existing four scenarios, under `agent-host` credentials | NexusOps.IntegrationTests | the rights suffice for every real flow | FR-009, FR-018, SC-004 |
| `BusRefusalTests` | NexusOps.IntegrationTests | with `order-service` credentials, a raw publish to `…:ApproveOrderAction` and `…:ExecuteOrderMutation` closes the channel `403`, and nothing changes; then the normal approval executes; and a MassTransit-level refused request times out with `ACCESS_REFUSED` logged | FR-012, FR-013, FR-018, SC-001, SC-005 |
| `BusUsersExistTests` | NexusOps.IntegrationTests | a connection opens with every participant's connection string | FR-001, FR-016 |

## 4. Live drill (FR-019)

Run it on the real AppHost, with the same data volumes before and after. Before is on master
`50f3666`; after is on the integrated branch.

- **The tool.** The forged publishes use a small raw-AMQP console. It reuses the spike's scratch app
  in `_handoff/028-bus-trust-spike-scratch/`, outside the repository.
- **Credentials.** They come from `/proc/<pid>/environ` of the named service's process
  (`ConnectionStrings__rabbitmq`), into a shell variable that is never echoed. Before the fix every
  process holds `guest`.
- **Identities.** alice and bob are the tokens a developer mints, as in feature 025.

| Step | Action | Before (expected) | After (expected) |
|---|---|---|---|
| 1 | alice requests a refund through `/api/chat`. With **order-service's** credential, publish `ApproveOrderAction` for that reference, `DecidedBy` = carol | consumed; the refund executes, and the row says decider carol | channel closed `403 … write access to exchange 'NexusOps.Contracts.Messages:ApproveOrderAction'`; the action stays `AwaitingApproval`; the order is untouched |
| 2 | With **agent-host's** credential, publish `ExecuteOrderMutation` (Refund, another order, an amount) | consumed; the order shows `refunded` with **no saga row** | `403 … 'NexusOps.Contracts.Messages:ExecuteOrderMutation'`; the order is untouched |
| 3 | With order-service's credential, publish `CompensateOrderMutation` setting `Delivered` on a refunded order | the status flips | `403`; the status is unchanged |
| 4 | With order-service's credential, bind a private queue to `…:ApproveOrderAction` | allowed | `403 read access` |
| 5 | With order-service's credential, publish to the default exchange with routing key `ExecuteOrderMutation` | consumed | `403 write access to exchange 'amq.default'` |
| 6 | bob approves alice's step-1 refund through `/approve` | (already executed in step 1) | `Executed`; the row reads requester alice, decider bob |
| 7 | `rabbitmqctl list_connections user name` | every connection is `guest` | one user per participant, connection named after it; `guest` held by none |
| 8 | Broker log after steps 1–5 | none | one `access_refused` per attempt, naming the user |
| 9 | An action left pending from **before** the switch, approved after it | none | `Executed` (FR-010). An approval taken after the switch stores a new-format reply address. An old-format address is used only by a request or approval *in flight across* the switch, a window too narrow to stage live, so `BoundedReplyTests` covers that case |

**Checks after the drill.** The drill log contains no password, no `amqp://` URI with credentials,
no bearer token and no caller name.
