using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using System.Security.Cryptography;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging;
using Npgsql;

namespace NexusOps.IntegrationTests;

/// <summary>
/// Boots the real <c>NexusOps.AppHost</c> topology via <c>Aspire.Hosting.Testing</c> against real
/// RabbitMQ and PostgreSQL containers and the real <c>NexusOps.WorkflowOrchestrator</c>,
/// <c>NexusOps.OrderService</c>, <c>NexusOps.InventoryService</c>, and <c>NexusOps.ProductService</c>
/// processes -- one instance shared by every test in <see cref="WorkflowOrchestratorIntegrationTests"/>
/// (ROADMAP.md Prompt 6).
/// </summary>
/// <remarks>
/// <c>agent-host</c>, <c>server</c>, <c>webfrontend</c>, and <c>notification-service</c> are removed
/// from the application model before it is built: <c>agent-host</c> fails
/// <c>ValidateOnStart()</c> without real Azure AI credentials (<c>AgentServiceExtensions.cs</c>),
/// and <c>server</c>/<c>webfrontend</c>/<c>notification-service</c> need npm tooling this suite has
/// no reason to depend on. <c>redis</c> is removed alongside them since nothing but
/// <c>agent-host</c> references it. What remains -- <c>rabbitmq</c>, <c>postgres</c>, the three
/// domain services, and <c>workflow-orchestrator</c> -- is exactly the message-bus boundary these
/// tests exercise directly via a MassTransit bus of their own, the same request/response pattern
/// <c>NexusOps.AgentHost/Tools/OrderTools.cs</c> and <c>Endpoints/ApprovalEndpoints.cs</c> use, so
/// no Azure AI credential is ever required (ROADMAP.md's credential-free CI constraint).
/// <c>ContainerMountAnnotation</c> is also stripped from every remaining resource (today: just
/// <c>postgres</c> and <c>rabbitmq</c>, the only two carrying <c>WithDataVolume()</c> in
/// <c>AppHost.cs</c>) -- Aspire derives that volume's name from
/// the AppHost project itself, not from how it was launched -- so this suite would otherwise share
/// the exact same named volume as a developer's own <c>dotnet run --project NexusOps.AppHost</c>,
/// failing Postgres startup outright if both run at once, and inheriting stale saga/outbox rows and
/// durable queues from prior dev sessions even when run alone.
/// <para>
/// Feature 028: every bus participant has a RabbitMQ user of its own, so this fixture connects as
/// <c>agent-host</c> (<c>rabbitmq-agent-host</c>), exactly as the real agent host does, and the
/// refusal tests open raw connections as other participants through
/// <see cref="GetBusConnectionStringAsync"/>. The <c>rabbitmq-&lt;participant&gt;</c> connection-string
/// resources and their password parameters stay in the model when the projects are removed. The
/// broker's definitions (users and permissions) are a <c>ContainerFileSystemCallbackAnnotation</c>, a
/// different type from the data volume's <c>ContainerMountAnnotation</c>, so stripping mounts leaves
/// them in place. Each run gets fresh passwords, supplied through configuration so they are never
/// written to the developer's AppHost user secrets.
/// </para>
/// </remarks>
public sealed class WorkflowOrchestratorFixture : IAsyncLifetime
{
    // The two "-installer" resources are separate from their parents: AddViteApp and WithNpm each
    // add one to run `npm install` in the app's folder. Removing only the parent leaves the
    // installer running, which needs npm and rewrites a developer's package-lock.json.
    private static readonly string[] ResourcesToRemove =
    [
        "agent-host", "server", "webfrontend", "webfrontend-installer",
        "notification-service", "notification-service-installer", "redis"
    ];

    private static readonly string[] ResourcesToWaitFor =
    [
        "rabbitmq", "postgres", "order-service", "inventory-service", "product-service", "workflow-orchestrator"
    ];

    // Generous headroom above production's own request-client timeouts (OrderTools.cs:
    // RootCauseTimeout=12s, ActionRequestTimeout=10s; AgentHost/Program.cs: Approve=25s, Reject=5s) --
    // a cold container/process start under CI load is slower than a warm local host, and these tests
    // must not flake on infrastructure latency the production timeouts were never sized for.
    private static readonly RequestTimeout InvestigationTimeout = RequestTimeout.After(s: 30);
    private static readonly RequestTimeout ActionRequestTimeout = RequestTimeout.After(s: 30);
    private static readonly RequestTimeout ApproveTimeout = RequestTimeout.After(s: 45);
    private static readonly RequestTimeout RejectTimeout = RequestTimeout.After(s: 20);

    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(5);

    private DistributedApplication _app = null!;
    private IHost _busHost = null!;

    public DistributedApplication App => _app;

    public IRequestClient<InvestigateOrderRootCause> RootCauseClient =>
        _busHost.Services.GetRequiredService<IRequestClient<InvestigateOrderRootCause>>();

    public IRequestClient<RequestOrderRefund> RefundClient =>
        _busHost.Services.GetRequiredService<IRequestClient<RequestOrderRefund>>();

    public IRequestClient<RequestOrderCancellation> CancellationClient =>
        _busHost.Services.GetRequiredService<IRequestClient<RequestOrderCancellation>>();

    public IRequestClient<ApproveOrderAction> ApproveClient =>
        _busHost.Services.GetRequiredService<IRequestClient<ApproveOrderAction>>();

    public IRequestClient<RejectOrderAction> RejectClient =>
        _busHost.Services.GetRequiredService<IRequestClient<RejectOrderAction>>();

    /// <summary>
    /// One <c>OrderActionSagaState</c> row, as the saga persisted it: the state, who requested the
    /// action and who decided it (feature 025, FR-020). Every identity part is null when unrecorded.
    /// Since feature 030 it also carries the recorded outcome (by name) and, for a
    /// <c>RequiresReconciliation</c> outcome, its reason.
    /// </summary>
    public sealed record OrderActionRow(
        string CurrentState,
        string? RequestedByIssuer, string? RequestedBySubject, string? RequestedByName,
        string? DecidedByIssuer, string? DecidedBySubject, string? DecidedByName,
        DateTimeOffset? DecidedAt,
        string? ExecutionOutcome = null, string? ReconciliationReason = null);

    /// <summary>
    /// Reads the saga row for <paramref name="correlationId"/> straight from PostgreSQL, or null when
    /// there is none. The audit answer to "who requested and who approved" lives in this row.
    /// </summary>
    public async Task<OrderActionRow?> ReadOrderActionRowAsync(Guid correlationId)
    {
        var connectionString = await _app.GetConnectionStringAsync("workfloworchestrator")
            ?? throw new InvalidOperationException("The workfloworchestrator connection string is unavailable.");

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT "CurrentState", "RequestedByIssuer", "RequestedBySubject", "RequestedByName",
                   "DecidedByIssuer", "DecidedBySubject", "DecidedByName", "DecidedAt",
                   "ExecutionOutcome", "ReconciliationReason"
            FROM "OrderActionSagaState" WHERE "CorrelationId" = @id
            """, connection);
        command.Parameters.AddWithValue("id", correlationId);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        return new OrderActionRow(
            reader.GetString(0), Text(1), Text(2), Text(3), Text(4), Text(5), Text(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            Text(8), Text(9));
    }

    public HttpClient CreateOrderServiceClient() => _app.CreateHttpClient("order-service");

    /// <summary>
    /// The connection string that logs in to the test broker as <paramref name="participant"/> (a
    /// <see cref="BusParticipant"/> name), for the refusal tests' raw clients. It holds that
    /// participant's password: never log it.
    /// </summary>
    public async Task<string> GetBusConnectionStringAsync(string participant)
    {
        if (!BusParticipant.All.Contains(participant))
        {
            throw new ArgumentException($"'{participant}' is not a bus participant.", nameof(participant));
        }

        return await _app.GetConnectionStringAsync($"rabbitmq-{participant}")
            ?? throw new InvalidOperationException($"The bus connection string of '{participant}' is unavailable.");
    }

    /// <summary>Stops a domain service resource and waits for it to fully exit.</summary>
    public async Task StopResourceAsync(string resourceName)
    {
        var result = await _app.ResourceCommands.ExecuteCommandAsync(resourceName, KnownResourceCommands.StopCommand);
        Assert.True(result.Success, $"Failed to stop resource '{resourceName}': {result.Message}");
        // A stopped .NET project resource (as opposed to a container) doesn't necessarily land on
        // "Exited" specifically -- wait for any of the known terminal states instead.
        await _app.ResourceNotifications.WaitForResourceAsync(resourceName, KnownResourceStates.TerminalStates)
            .WaitAsync(StartupTimeout);
    }

    /// <summary>Restarts a previously-stopped domain service resource and waits for it to become healthy again.</summary>
    public async Task StartResourceAsync(string resourceName)
    {
        var result = await _app.ResourceCommands.ExecuteCommandAsync(resourceName, KnownResourceCommands.StartCommand);
        Assert.True(result.Success, $"Failed to start resource '{resourceName}': {result.Message}");
        await _app.ResourceNotifications.WaitForResourceHealthyAsync(resourceName)
            .WaitAsync(StartupTimeout);
    }

    public async Task InitializeAsync()
    {
        // xUnit v2 does not reliably call DisposeAsync() when IAsyncLifetime.InitializeAsync()
        // itself throws (a fixture that never finished initializing is not treated as needing
        // teardown) -- without this try/catch, a health-wait timeout or a missing connection string
        // here would leak the containers and the four spawned dotnet processes past the test run,
        // for someone to notice next only as mysteriously-already-running ports or a stale Docker
        // volume. Clean up whatever was actually started before rethrowing.
        try
        {
            var appHost = await DistributedApplicationTestingBuilder.CreateAsync<Projects.NexusOps_AppHost>();

            // Fresh bus passwords for this run, from configuration: the parameter resources read
            // Parameters:<name> before falling back to their persisted user-secrets default, so a test
            // run neither reuses nor writes the developer's own AppHost secrets.
            foreach (var participant in BusParticipant.All)
            {
                appHost.Configuration[$"Parameters:rabbitmq-{participant}-password"] =
                    Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            }

            foreach (var name in ResourcesToRemove)
            {
                if (appHost.Resources.TryGetByName(name, out var resource))
                {
                    appHost.Resources.Remove(resource);
                }
            }

            // Strip every remaining resource's WithDataVolume() mount (currently postgres and
            // rabbitmq carry one) so this suite never touches a developer's own
            // dotnet run --project NexusOps.AppHost data (see the class-level remarks). Applied to
            // every resource, not a hardcoded name list, so a future resource gaining
            // WithDataVolume() in AppHost.cs can't silently regress to sharing that volume too.
            // Only ContainerMountAnnotation is removed: the broker's users and permissions are a
            // ContainerFileSystemCallbackAnnotation, which must stay (feature 028).
            foreach (var resource in appHost.Resources)
            {
                foreach (var mount in resource.Annotations.OfType<ContainerMountAnnotation>().ToList())
                {
                    resource.Annotations.Remove(mount);
                }
            }

            var broker = appHost.Resources.Single(r => r.Name == "rabbitmq");
            if (!broker.Annotations.OfType<ContainerFileSystemCallbackAnnotation>().Any())
            {
                throw new InvalidOperationException(
                    "The test broker has no bus definitions: without them it would have no participant users.");
            }

            _app = await appHost.BuildAsync();
            await _app.StartAsync();

            foreach (var resourceName in ResourcesToWaitFor)
            {
                await _app.ResourceNotifications.WaitForResourceHealthyAsync(resourceName).WaitAsync(StartupTimeout);
            }

            // The agent host's own identity: the one participant allowed to send these requests.
            var rabbitConnectionString = await GetBusConnectionStringAsync(BusParticipant.AgentHost);

            // Mirrors AgentHost's own bus setup (Program.cs) exactly: request clients only, no
            // consumers of our own, so this test process talks to the sagas over the real bus the
            // same way AgentHost does -- the message-bus boundary itself, not AgentHost's HTTP/LLM
            // layer.
            var busHostBuilder = Host.CreateApplicationBuilder();
            busHostBuilder.Services.AddMassTransit(x =>
            {
                x.AddRequestClient<InvestigateOrderRootCause>(InvestigationTimeout);
                x.AddRequestClient<RequestOrderRefund>(ActionRequestTimeout);
                x.AddRequestClient<RequestOrderCancellation>(ActionRequestTimeout);
                x.AddRequestClient<ApproveOrderAction>(ApproveTimeout);
                x.AddRequestClient<RejectOrderAction>(RejectTimeout);

                x.UsingRabbitMq((context, cfg) =>
                {
                    cfg.UseNexusOpsHost(BusParticipant.AgentHost, rabbitConnectionString);
                    cfg.ConfigureEndpoints(context);
                });
            });

            _busHost = busHostBuilder.Build();
            await _busHost.StartAsync();
        }
        catch
        {
            // Best-effort teardown -- a partially-started app can itself throw while disposing
            // (e.g. a container that's still mid-startup), and that secondary failure must never
            // replace the real reason initialization failed.
            try
            {
                await DisposeAsync();
            }
            catch
            {
                // Swallowed deliberately: the original exception below is the one that matters.
            }

            throw;
        }
    }

    public async Task DisposeAsync()
    {
        if (_busHost is not null)
        {
            await _busHost.StopAsync();
            _busHost.Dispose();
        }

        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}
