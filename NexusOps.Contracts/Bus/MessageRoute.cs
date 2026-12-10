using System.Reflection;
using MassTransit;

namespace NexusOps.Contracts.Bus;

/// <summary>Who may be trusted to send a message type (research D2).</summary>
public enum TrustClass
{
    /// <summary>A request or decision made on behalf of a person: only the agent host may send it.</summary>
    HumanAuthority,

    /// <summary>A command that changes domain data, or a notification: only the orchestrator may send it.</summary>
    Execution,

    /// <summary>Internal traffic of the orchestrator: commands, events and finding requests.</summary>
    Internal,
}

/// <summary>How a type is sent.</summary>
public enum RouteKind
{
    /// <summary>Published to the type's exchange: a fan-out event or command. It has no reply.</summary>
    Publish,

    /// <summary>
    /// Sent by a request client. The type's consumers reply into the publisher's own reply endpoint
    /// (<c>&lt;publisher&gt;_bus_…</c>).
    /// </summary>
    Request,
}

/// <summary>A queue-and-exchange pair a participant consumes from, named exactly as on the broker.</summary>
/// <param name="Name">The endpoint name: MassTransit's formatted consumer name, a manual saga endpoint, or notification-service's queue.</param>
/// <param name="Owner">The <see cref="BusParticipant"/> that runs the consumer.</param>
public sealed record ConsumerEndpoint(string Name, string Owner);

/// <summary>One message type's place on the bus: who may send it and who consumes it.</summary>
/// <param name="MessageType">The contract type.</param>
/// <param name="TrustClass">The class of authority needed to send it.</param>
/// <param name="Publisher">The one participant with write rights on the type's exchange.</param>
/// <param name="Kind">Whether the type is published or sent by a request client.</param>
/// <param name="Consumers">The endpoints the type's exchange is bound into.</param>
public sealed record MessageRoute(
    Type MessageType,
    TrustClass TrustClass,
    string Publisher,
    RouteKind Kind,
    IReadOnlyList<ConsumerEndpoint> Consumers)
{
    /// <summary>
    /// The exchange MassTransit publishes the type to: its <see cref="EntityNameAttribute"/> when it
    /// has one, otherwise <c>Namespace:Name</c>.
    /// </summary>
    public string EntityName =>
        MessageType.GetCustomAttribute<EntityNameAttribute>()?.EntityName
        ?? $"{MessageType.Namespace}:{MessageType.Name}";
}
