namespace NexusOps.Contracts.Bus;

/// <summary>
/// The services that connect to the message bus, each under an identity of its own (feature 028).
/// </summary>
/// <remarks>
/// A participant's name is the Aspire resource name, the RabbitMQ user name, the connection name,
/// and the prefix of its reply endpoint (<c>&lt;name&gt;_bus_</c>). It is also the suffix of its
/// password parameter (<c>rabbitmq-&lt;name&gt;-password</c>) and of its connection-string resource
/// (<c>rabbitmq-&lt;name&gt;</c>). <c>NexusOps.IntegrationTests</c> connects as
/// <see cref="AgentHost"/> and is not a participant of its own.
/// </remarks>
public static class BusParticipant
{
    public const string AgentHost = "agent-host";
    public const string WorkflowOrchestrator = "workflow-orchestrator";
    public const string OrderService = "order-service";
    public const string InventoryService = "inventory-service";
    public const string ProductService = "product-service";
    public const string NotificationService = "notification-service";

    /// <summary>Every participant, in a fixed order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        AgentHost,
        WorkflowOrchestrator,
        OrderService,
        InventoryService,
        ProductService,
        NotificationService,
    ];
}
