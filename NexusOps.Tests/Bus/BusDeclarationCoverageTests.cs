using System.Reflection;
using System.Text.RegularExpressions;
using MassTransit;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Messages;

namespace NexusOps.Tests.Bus;

/// <summary>Locates files in the repository from the test's bin directory.</summary>
internal static class BusTestPaths
{
    public static string RepositoryRoot { get; } = FindRoot();

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NexusOps.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NexusOps.sln was not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>
/// The declaration (<see cref="BusDeclaration"/>) must cover every contract and match what MassTransit
/// and notification-service really use (feature 028, FR-015, SC-007).
/// </summary>
public sealed class BusDeclarationCoverageTests
{
    private static readonly Type[] MessageTypes = typeof(NotificationRequested).Assembly
        .GetTypes()
        .Where(t => t.Namespace == "NexusOps.Contracts.Messages" && t.IsClass && !t.IsNested
            && t.GetCustomAttribute<System.Runtime.CompilerServices.CompilerGeneratedAttribute>() is null)
        .Where(t => t.GetMethod("<Clone>$") is not null) // a record
        .ToArray();

    /// <summary>Consumer class per non-saga endpoint, so a rename of either side is caught.</summary>
    private static readonly (string Endpoint, Type Consumer)[] ConsumerClasses =
    [
        ("ExecuteOrderMutation", typeof(OrderService.Consumers.ExecuteOrderMutationConsumer)),
        ("CompensateOrderMutation", typeof(OrderService.Consumers.CompensateOrderMutationConsumer)),
        ("RequestOrderFinding", typeof(OrderService.Consumers.RequestOrderFindingConsumer)),
        ("ExecuteInventoryRestock", typeof(InventoryService.Consumers.ExecuteInventoryRestockConsumer)),
        ("RequestInventoryFinding", typeof(InventoryService.Consumers.RequestInventoryFindingConsumer)),
        ("RequestProductFinding", typeof(ProductService.Consumers.RequestProductFindingConsumer)),
        ("OrderActionValidation", typeof(global::NexusOps.WorkflowOrchestrator.OrderAction.OrderActionValidationConsumer)),
        ("OrderActionExecution", typeof(global::NexusOps.WorkflowOrchestrator.OrderAction.OrderActionExecutionConsumer)),
        ("PendingOrderActions", typeof(global::NexusOps.WorkflowOrchestrator.OrderAction.PendingOrderActionsConsumer)),
        ("InvestigationFanOut", typeof(global::NexusOps.WorkflowOrchestrator.OrderInvestigation.InvestigationFanOutConsumer)),
    ];

    private static readonly string[] ManualEndpoints = ["OrderActionSagaState", "OrderInvestigationSagaState", BusDeclaration.NotificationQueue];

    [Fact]
    public void The_message_contracts_are_found()
    {
        // Guards the reflection filter: 29 records today, one of which is not a message.
        Assert.Contains(typeof(ApproveOrderAction), MessageTypes);
        Assert.Contains(typeof(InventoryRestockLine), MessageTypes);
        Assert.Equal(29, MessageTypes.Length);
    }

    [Fact]
    public void Every_message_record_is_declared_exactly_once()
    {
        var declared = BusDeclaration.Routes.Select(r => r.MessageType)
            .Concat(BusDeclaration.ResponseTypes)
            .ToList();

        var missing = MessageTypes
            .Where(t => t != typeof(InventoryRestockLine))
            .Where(t => !declared.Contains(t))
            .Select(t => t.Name)
            .ToList();
        Assert.True(missing.Count == 0, "Not in BusDeclaration.Routes or ResponseTypes: " + string.Join(", ", missing));

        var duplicated = declared.GroupBy(t => t).Where(g => g.Count() > 1).Select(g => g.Key.Name).ToList();
        Assert.True(duplicated.Count == 0, "Declared more than once: " + string.Join(", ", duplicated));

        var unknown = declared.Where(t => !MessageTypes.Contains(t)).Select(t => t.Name).ToList();
        Assert.True(unknown.Count == 0, "Declared but not a record in NexusOps.Contracts.Messages: " + string.Join(", ", unknown));
        Assert.DoesNotContain(typeof(InventoryRestockLine), declared);
    }

    [Fact]
    public void The_declaration_has_twenty_three_routes_and_five_response_types()
    {
        Assert.Equal(23, BusDeclaration.Routes.Count);
        Assert.Equal(5, BusDeclaration.ResponseTypes.Count);
    }

    [Fact]
    public void Every_route_has_one_publisher_who_is_a_participant()
    {
        foreach (var route in BusDeclaration.Routes)
        {
            Assert.False(string.IsNullOrWhiteSpace(route.Publisher), route.MessageType.Name + " has no publisher");
            Assert.Contains(route.Publisher, BusParticipant.All);
            Assert.NotEmpty(route.Consumers);
            foreach (var consumer in route.Consumers)
            {
                Assert.Contains(consumer.Owner, BusParticipant.All);
            }
        }
    }

    [Fact]
    public void Trust_class_follows_the_publisher()
    {
        foreach (var route in BusDeclaration.Routes)
        {
            var expected = route.TrustClass == TrustClass.HumanAuthority
                ? BusParticipant.AgentHost
                : BusParticipant.WorkflowOrchestrator;
            Assert.True(route.Publisher == expected, $"{route.MessageType.Name}: {route.TrustClass} is published by {route.Publisher}");
        }
    }

    [Fact]
    public void Entity_names_equal_what_MassTransits_RabbitMq_topology_produces()
    {
        // Building (not starting) a bus does not connect; its topology holds the entity-name formatter.
        var bus = global::MassTransit.Bus.Factory.CreateUsingRabbitMq(cfg => cfg.Host("localhost"));
        var method = typeof(NexusOpsBusProbe).GetMethod(nameof(NexusOpsBusProbe.EntityNameOf))!;

        foreach (var route in BusDeclaration.Routes)
        {
            var actual = (string)method.MakeGenericMethod(route.MessageType).Invoke(null, [bus])!;
            Assert.Equal(actual, route.EntityName);
        }

        Assert.Equal("notification-requested", new MessageRoute(typeof(NotificationRequested), TrustClass.Execution, "x", RouteKind.Publish, []).EntityName);
    }

    [Fact]
    public void Consumer_endpoints_equal_the_names_MassTransit_gives_the_consumers()
    {
        var declared = BusDeclaration.Routes.SelectMany(r => r.Consumers).Select(c => c.Name).Distinct().ToList();

        foreach (var (endpoint, consumer) in ConsumerClasses)
        {
            var formatted = (string)typeof(DefaultEndpointNameFormatter)
                .GetMethod(nameof(DefaultEndpointNameFormatter.Consumer))!
                .MakeGenericMethod(consumer)
                .Invoke(DefaultEndpointNameFormatter.Instance, null)!;
            Assert.Equal(formatted, endpoint);
            Assert.Contains(endpoint, declared);
        }

        var unexplained = declared
            .Where(n => !ManualEndpoints.Contains(n) && ConsumerClasses.All(c => c.Endpoint != n))
            .ToList();
        Assert.True(unexplained.Count == 0, "Endpoints with no consumer class listed in this test: " + string.Join(", ", unexplained));
    }

    [Fact]
    public void Each_endpoint_has_one_owner()
    {
        var conflicts = BusDeclaration.Routes.SelectMany(r => r.Consumers)
            .GroupBy(c => c.Name)
            .Where(g => g.Select(c => c.Owner).Distinct().Count() > 1)
            .Select(g => g.Key)
            .ToList();
        Assert.True(conflicts.Count == 0, "Endpoints with more than one owner: " + string.Join(", ", conflicts));
    }

    [Fact]
    public void Notification_names_equal_the_constants_in_notification_service()
    {
        var source = File.ReadAllText(Path.Combine(BusTestPaths.RepositoryRoot, "notification-service", "src", "amqpConsumer.ts"));

        string Constant(string name)
        {
            var match = Regex.Match(source, @"const\s+" + name + @"\s*=\s*""([^""]+)""");
            Assert.True(match.Success, name + " not found in amqpConsumer.ts");
            return match.Groups[1].Value;
        }

        Assert.Equal(Constant("EXCHANGE_NAME"), BusDeclaration.NotificationExchange);
        Assert.Equal(Constant("QUEUE_NAME"), BusDeclaration.NotificationQueue);
        Assert.Equal(BusDeclaration.NotificationQueue + "_error", Constant("ERROR_QUEUE_NAME"));
    }
}

/// <summary>Reads an entity name off a built bus's topology, for a type known only at run time.</summary>
internal static class NexusOpsBusProbe
{
    public static string EntityNameOf<T>(IBusControl bus) where T : class =>
        bus.Topology.Message<T>().EntityName;
}
