using System.Reflection;
using MassTransit;
using MassTransit.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.Contracts.Bus;

namespace NexusOps.Tests.Bus;

/// <summary>
/// Feature 028 (user story 4): what each host registers on its bus cannot drift from
/// <see cref="BusDeclaration.Routes"/>, which the broker's rights are generated from. Nothing is
/// started: the registrations are read from the service collection.
/// </summary>
public class BusRegistrationMatchTests
{
    private static readonly Dictionary<string, Action<IServiceCollection, IConfiguration>> Registrations = new()
    {
        [BusParticipant.AgentHost] = (s, c) => NexusOps.AgentHost.Messaging.AgentHostBus.AddAgentHostBus(s, c),
        [BusParticipant.WorkflowOrchestrator] = (s, c) => NexusOps.WorkflowOrchestrator.Messaging.WorkflowOrchestratorBus.AddWorkflowOrchestratorBus(s, c),
        [BusParticipant.OrderService] = (s, c) => NexusOps.OrderService.Messaging.OrderServiceBus.AddOrderServiceBus(s, c),
        [BusParticipant.InventoryService] = (s, c) => NexusOps.InventoryService.Messaging.InventoryServiceBus.AddInventoryServiceBus(s, c),
        [BusParticipant.ProductService] = (s, c) => NexusOps.ProductService.Messaging.ProductServiceBus.AddProductServiceBus(s, c),
    };

    /// <summary>
    /// Request types agent-host sends but never registers: <c>OrderTools</c> mints their clients per
    /// call through <c>IClientFactory</c>, so the container never sees them. The list is checked
    /// against the declaration in both directions, and a type that gets registered through DI must
    /// leave it.
    /// </summary>
    private static readonly string[] AgentHostFactoryMintedRequests =
        [nameof(Contracts.Messages.InvestigateOrderRootCause), nameof(Contracts.Messages.RequestOrderRefund), nameof(Contracts.Messages.RequestOrderCancellation)];

    public static TheoryData<string> Participants() => new(Registrations.Keys);

    private static ServiceCollection Register(string participant)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://dummy:dummy@localhost:5672" })
            .Build();
        var services = new ServiceCollection();
        Registrations[participant](services, configuration);
        return services;
    }

    private static string ConsumerEndpointName(Type consumerType) =>
        (string)typeof(DefaultEndpointNameFormatter).GetMethod(nameof(DefaultEndpointNameFormatter.Consumer))!
            .MakeGenericMethod(consumerType).Invoke(DefaultEndpointNameFormatter.Instance, null)!;

    [Theory]
    [MemberData(nameof(Participants))]
    public void Consumed_endpoints_match_the_declaration(string participant)
    {
        var services = Register(participant);

        // Consumers: the endpoint MassTransit names them, with the message types they handle.
        var registered = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var d in services.Where(d => d.ServiceType == typeof(IConsumerRegistration)))
        {
            var consumerType = d.ImplementationInstance!.GetType().GetGenericArguments()[0];
            var endpoint = ConsumerEndpointName(consumerType);
            foreach (var message in consumerType.GetInterfaces()
                         .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IConsumer<>))
                         .Select(i => i.GetGenericArguments()[0]))
                registered.Add($"{endpoint} <- {message.Name}");
        }

        // Sagas have manual endpoints named for their state type; the events they handle are not
        // enumerable without starting the bus, so the endpoint name stands for them.
        var sagaEndpoints = services.Where(d => d.ServiceType == typeof(ISagaRegistration))
            .Select(d => d.ImplementationInstance!.GetType().GetGenericArguments()[^1].Name)
            .ToHashSet();

        var declared = new SortedSet<string>(StringComparer.Ordinal);
        var declaredSagaEndpoints = new HashSet<string>();
        foreach (var route in BusDeclaration.Routes)
        foreach (var consumer in route.Consumers.Where(c => c.Owner == participant))
        {
            if (consumer.Name.EndsWith("SagaState", StringComparison.Ordinal)) declaredSagaEndpoints.Add(consumer.Name);
            else declared.Add($"{consumer.Name} <- {route.MessageType.Name}");
        }

        Assert.True(declared.SetEquals(registered),
            $"{participant}: consumers differ from BusDeclaration.Routes.\n" +
            $"  registered but not declared: [{string.Join("; ", registered.Except(declared))}]\n" +
            $"  declared but not registered: [{string.Join("; ", declared.Except(registered))}]");
        Assert.True(declaredSagaEndpoints.SetEquals(sagaEndpoints),
            $"{participant}: saga endpoints differ from BusDeclaration.Routes.\n" +
            $"  registered but not declared: [{string.Join("; ", sagaEndpoints.Except(declaredSagaEndpoints))}]\n" +
            $"  declared but not registered: [{string.Join("; ", declaredSagaEndpoints.Except(sagaEndpoints))}]");
    }

    [Theory]
    [MemberData(nameof(Participants))]
    public void Request_clients_match_the_declaration(string participant)
    {
        var services = Register(participant);

        var registered = services
            .Select(d => d.ServiceType)
            .Where(t => t.IsGenericType && !t.ContainsGenericParameters && t.GetGenericTypeDefinition() == typeof(IRequestClient<>))
            .Select(t => t.GetGenericArguments()[0].Name)
            .ToHashSet();

        var declared = BusDeclaration.Routes
            .Where(r => r.Kind == RouteKind.Request && r.Publisher == participant)
            .Select(r => r.MessageType.Name)
            .ToHashSet();

        if (participant == BusParticipant.AgentHost)
        {
            var exempt = AgentHostFactoryMintedRequests.ToHashSet();
            var alsoRegistered = exempt.Intersect(registered).ToList();
            Assert.True(alsoRegistered.Count == 0,
                $"agent-host registers [{string.Join("; ", alsoRegistered)}] through DI, so it no longer needs the IClientFactory exception: remove it from AgentHostFactoryMintedRequests.");
            var notDeclared = exempt.Except(declared).ToList();
            Assert.True(notDeclared.Count == 0,
                $"AgentHostFactoryMintedRequests lists [{string.Join("; ", notDeclared)}], which BusDeclaration.Routes does not declare as agent-host Request routes.");
            registered.UnionWith(exempt);
        }

        Assert.True(declared.SetEquals(registered),
            $"{participant}: request clients differ from BusDeclaration.Routes.\n" +
            $"  registered but not declared: [{string.Join("; ", registered.Except(declared))}]\n" +
            $"  declared but not registered: [{string.Join("; ", declared.Except(registered))}]");
    }
}
