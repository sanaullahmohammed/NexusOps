using System.Text.RegularExpressions;
using NexusOps.Contracts.Bus;

namespace NexusOps.Messaging.BusTopology;

/// <summary>One participant's RabbitMQ permissions: three anchored regexes, <c>^(a|b|…)$</c>, or <c>^$</c> when empty.</summary>
public sealed record ParticipantRights(string Configure, string Write, string Read);

/// <summary>
/// Turns the bus declaration into one RabbitMQ permission entry per participant (feature 028,
/// research D3). It knows no message type by name: everything comes from the routes it is given.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A publisher gets configure and write on the type's exchange.</item>
/// <item>A consumer endpoint's owner gets configure on the endpoint, its <c>_error</c> and
/// <c>_skipped</c> pair and the consumed exchange; write on the endpoint and its pair; and read on
/// the endpoint and the consumed exchange.</item>
/// <item>Every MassTransit participant gets all three on <c>&lt;self&gt;_bus_.*</c>, its own reply endpoint.</item>
/// <item>For each <see cref="RouteKind.Request"/> route, every consumer's owner gets configure and
/// write on <c>&lt;publisher&gt;_bus_.*</c>, so it can reply into the requester's endpoint and nowhere else.</item>
/// <item><c>notification-service</c> is an amqplib client, not a MassTransit bus: it gets its literal
/// queue and exchange, and the queue's <c>_error</c> name, where it sets aside what it cannot read
/// (feature 039). It gets no <c>_skipped</c> name, which only MassTransit uses, and no reply endpoint.</item>
/// </list>
/// </remarks>
public static class RightsGenerator
{
    private const string ReplyEndpointMarker = "_bus_";

    /// <summary>Participants that connect with a raw AMQP client rather than a MassTransit bus.</summary>
    private static readonly HashSet<string> RawClients = [BusParticipant.NotificationService];

    public static IReadOnlyDictionary<string, ParticipantRights> Generate(IReadOnlyList<MessageRoute> routes)
    {
        var grants = new Dictionary<string, Grants>(StringComparer.Ordinal);

        Grants For(string participant)
        {
            if (!grants.TryGetValue(participant, out var entry))
            {
                grants[participant] = entry = new Grants();
            }

            return entry;
        }

        foreach (var route in routes)
        {
            var exchange = Literal(route.EntityName);

            var publisher = For(route.Publisher);
            publisher.Configure.Add(exchange);
            publisher.Write.Add(exchange);

            foreach (var consumer in route.Consumers)
            {
                var owner = For(consumer.Owner);
                var endpoint = Literal(consumer.Name);

                owner.Configure.Add(exchange);
                owner.Read.Add(exchange);
                owner.Configure.Add(endpoint);
                owner.Write.Add(endpoint);
                owner.Read.Add(endpoint);

                string[] setAside = RawClients.Contains(consumer.Owner) ? ["_error"] : ["_error", "_skipped"];
                foreach (var suffix in setAside)
                {
                    // Read as well: a failed message is set aside by binding <endpoint>_error to the
                    // exchange of that name, and RabbitMQ allows a bind only with read on the source
                    // exchange. A regex matches by name, so the owner can read its own queue too.
                    var name = Literal(consumer.Name + suffix);
                    owner.Configure.Add(name);
                    owner.Write.Add(name);
                    owner.Read.Add(name);
                }

                // A responder replies into the requester's own reply endpoint, and only that one.
                if (route.Kind == RouteKind.Request && consumer.Owner != route.Publisher)
                {
                    var replies = ReplyEndpoints(route.Publisher);
                    owner.Configure.Add(replies);
                    owner.Write.Add(replies);
                }
            }
        }

        // Each MassTransit bus owns the reply endpoint named after it.
        foreach (var participant in grants.Keys.Where(p => !RawClients.Contains(p)).ToList())
        {
            var own = ReplyEndpoints(participant);
            var entry = grants[participant];
            entry.Configure.Add(own);
            entry.Write.Add(own);
            entry.Read.Add(own);
        }

        var ordered = BusParticipant.All.Where(grants.ContainsKey)
            .Concat(grants.Keys.Except(BusParticipant.All).OrderBy(p => p, StringComparer.Ordinal));

        return ordered.ToDictionary(
            p => p,
            p => new ParticipantRights(Anchor(grants[p].Configure), Anchor(grants[p].Write), Anchor(grants[p].Read)),
            StringComparer.Ordinal);
    }

    private static string Literal(string name) => Regex.Escape(name);

    private static string ReplyEndpoints(string participant) => Regex.Escape(participant + ReplyEndpointMarker) + ".*";

    private static string Anchor(SortedSet<string> alternatives) =>
        alternatives.Count == 0 ? "^$" : "^(" + string.Join('|', alternatives) + ")$";

    private sealed class Grants
    {
        public SortedSet<string> Configure { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> Write { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> Read { get; } = new(StringComparer.Ordinal);
    }
}
