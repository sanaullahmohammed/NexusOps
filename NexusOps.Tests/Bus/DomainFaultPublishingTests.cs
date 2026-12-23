using MassTransit;
using MassTransit.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.Contracts.Bus;
using NexusOps.Messaging;

namespace NexusOps.Tests.Bus;

/// <summary>
/// Feature 030 (research D8, F0 Q6): the domain services' endpoints do not publish <c>Fault&lt;T&gt;</c> or
/// <c>ReceiveFault</c> events either, since the broker refuses the declare and the poison loops instead of
/// reaching <c>_error</c>. A request's fault still goes to its response address.
/// </summary>
public class DomainFaultPublishingTests
{
    private static readonly Dictionary<string, Action<IServiceCollection, IConfiguration>> Registrations = new()
    {
        [BusParticipant.OrderService] = (s, c) => NexusOps.OrderService.Messaging.OrderServiceBus.AddOrderServiceBus(s, c),
        [BusParticipant.InventoryService] = (s, c) => NexusOps.InventoryService.Messaging.InventoryServiceBus.AddInventoryServiceBus(s, c),
        [BusParticipant.ProductService] = (s, c) => NexusOps.ProductService.Messaging.ProductServiceBus.AddProductServiceBus(s, c),
    };

    public static TheoryData<string> Participants() => new(Registrations.Keys);

    [Fact]
    public void The_shared_method_turns_fault_publishing_off()
    {
        var endpoint = System.Reflection.DispatchProxy.Create<IReceiveEndpointConfigurator, OrchestratorFaultPublishingTests.Recorder>();

        NexusOpsBusExtensions.DisableFaultPublishing(endpoint);

        Assert.Equal(false, ((OrchestratorFaultPublishingTests.Recorder)(object)endpoint).Sets["PublishFaults"]);
    }

    [Theory]
    [MemberData(nameof(Participants))]
    public void The_registration_includes_the_endpoint_callback_and_it_turns_fault_publishing_off(string participant)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://dummy:dummy@localhost:5672" })
            .Build();
        var services = new ServiceCollection();
        Registrations[participant](services, configuration);

        Assert.Contains(services, d => d.ServiceType == typeof(Bind<IBus, IConfigureReceiveEndpoint>));
        using var provider = services.BuildServiceProvider();
        var configurator = provider.GetRequiredService<Bind<IBus, IConfigureReceiveEndpoint>>().Value;

        var endpoint = System.Reflection.DispatchProxy.Create<IReceiveEndpointConfigurator, OrchestratorFaultPublishingTests.Recorder>();
        configurator.Configure("AnyEndpoint", endpoint);

        Assert.Equal(false, ((OrchestratorFaultPublishingTests.Recorder)(object)endpoint).Sets["PublishFaults"]);
    }
}
