# Contract: AppHost Provisioning of Bus Identities

**Covers** FR-001 to FR-003, FR-016, FR-017 and FR-020, plus SC-003 and SC-008. The design is in
research D6. Everything below is verified first, in Foundation.

## Resources

| Resource | Kind | Referenced by |
|---|---|---|
| `rabbitmq` | `AddRabbitMQ("rabbitmq").WithManagementPlugin().WithDataVolume()`, unchanged | **no project**. Its admin user serves Aspire's health check and the operator. |
| `rabbitmq-<participant>-password` (×6) | secret parameter, generated with `Special = false`, persisted | its connection string, and the definitions callback |
| `rabbitmq-<participant>` (×6) | `AddConnectionString`, `amqp://<participant>:{password}@{host}:{port}` from `rabbitmq.PrimaryEndpoint` | that project only, as `WithReference(cs, connectionName: "rabbitmq")` |

**Rules.**
- Every service still reads `ConnectionStrings:rabbitmq`. No service changes how it reads its
  credential, notification-service's `process.env.ConnectionStrings__rabbitmq` included.
- `WaitFor(rabbitmq)` stays on every project that uses the bus.
- `AppHost.cs` loops over the participant list from `NexusOps.Contracts/Bus/`. It holds no message
  type names (Principle V, research D5).

## Files placed in the broker container

Both are placed by `WithContainerFiles`, generated in the callback at container creation:

| Path | Content |
|---|---|
| `/etc/rabbitmq/conf.d/20-nexusops-definitions.conf` | `load_definitions = /etc/rabbitmq/nexusops-definitions.json` |
| `/etc/rabbitmq/nexusops-definitions.json` | the DefinitionsDocument (`data-model.md`): the admin user with tag `administrator`, six untagged participant users with plaintext passwords, vhost `/`, and seven permission entries |

**Invariants.**
- The document always contains the admin user and vhost `/`. Without them, RabbitMQ skips seeding
  its default user, and Aspire's health check never passes (E8).
- No password appears in any tracked file. Values come only from the parameters, resolved in the
  callback.
- A malformed document stops the broker from booting, so a unit test parses the generator's output.

**Fallback.** Use it if Foundation shows that the callback cannot resolve parameter values, or that
it does not re-run when the container is recreated. The AppHost writes the same two files at startup
to a git-ignored directory under `obj/`, and mounts them with `WithBindMount`. The integration
fixture then keeps that one mount when it strips data volumes.

## Local behaviour

| Situation | Result |
|---|---|
| First `dotnet run --project NexusOps.AppHost` after the upgrade | Parameters are generated and persisted. The broker loads the users. Services connect as themselves. No manual step. |
| An existing broker data volume | Definitions are additive. The old `guest` survives, held by no service, and participant users are created or updated on every boot. |
| A persisted password deleted from the AppHost's user secrets | Regenerated on the next run, then applied by the next boot's definitions. |
| `NexusOps.IntegrationTests` | Fresh parameters and an ephemeral broker on every run. The fixture connects with `rabbitmq-agent-host`. |

## Production (documented, not deployed; FR-020)

- **Per participant**, a Kubernetes Secret holding its connection string, mounted only into its pod.
- **Users and permissions**, from one of:
  - the generated definitions document, mounted from a Secret at `load_definitions`;
  - RabbitMQ Messaging Topology Operator `User` and `Permission` resources;
  - a managed broker's API.
- **Rollout and rotation**, per research D10: additive users first, then services one at a time,
  then `guest` removed. Rotation alternates two users per participant.
