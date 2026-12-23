using MassTransit;
using Microsoft.Extensions.Configuration;

namespace NexusOps.Messaging;

/// <summary>The one way every NexusOps host (and the integration fixture) connects to RabbitMQ (feature 028).</summary>
public static class NexusOpsBusExtensions
{
    /// <summary>
    /// Connects as <paramref name="participant"/> with <c>ConnectionStrings:rabbitmq</c>: the broker
    /// names the connection after the service, and the bus's reply endpoint is pinned to
    /// <c>&lt;participant&gt;_bus_…</c>, which is the only reply name the broker lets that
    /// participant's responders write to (research D4).
    /// </summary>
    public static void UseNexusOpsHost(this IRabbitMqBusFactoryConfigurator cfg, string participant, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("rabbitmq")
            ?? throw new InvalidOperationException("Missing required configuration: ConnectionStrings:rabbitmq");
        cfg.UseNexusOpsHost(participant, connectionString);
    }

    /// <summary>The same, from a connection string already in hand (the integration fixture).</summary>
    public static void UseNexusOpsHost(this IRabbitMqBusFactoryConfigurator cfg, string participant, string connectionString)
    {
        cfg.Host(new Uri(connectionString), h => h.ConnectionName(participant));
        cfg.OverrideDefaultBusEndpointQueueName($"{participant}_bus_{NewId.NextGuid():N}");
    }

    /// <summary>
    /// Stops a receive endpoint publishing <c>Fault&lt;T&gt;</c> and <c>ReceiveFault</c> events (feature 030,
    /// D8). No participant may configure the <c>MassTransit:Fault--…</c> exchanges, and nothing consumes
    /// those events; a refused declare closes the receive channel and the message loops instead of reaching
    /// <c>_error</c>. A request's fault still goes to its response or fault address.
    /// </summary>
    public static void DisableFaultPublishing(IReceiveEndpointConfigurator endpoint) => endpoint.PublishFaults = false;

    /// <summary>
    /// Disables fault publishing on every endpoint <c>ConfigureEndpoints</c> creates. It does not reach a
    /// manual <c>ReceiveEndpoint</c>, which must call <see cref="DisableFaultPublishing"/> itself.
    /// </summary>
    public static void DisableFaultPublishingOnConfiguredEndpoints(this IBusRegistrationConfigurator configurator) =>
        configurator.AddConfigureEndpointsCallback((context, name, e) => DisableFaultPublishing(e));
}
