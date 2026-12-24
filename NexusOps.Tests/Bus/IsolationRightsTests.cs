using System.Text.Json;
using System.Text.RegularExpressions;
using NexusOps.Contracts.Bus;
using NexusOps.Messaging.BusTopology;

namespace NexusOps.Tests.Bus;

/// <summary>
/// Story 3 (feature 028): no reading, tapping, rebinding or deleting across participants, no forged
/// replies, and no administrator among the participants.
/// </summary>
public sealed class IsolationRightsTests
{
    private static readonly IReadOnlyList<MessageRoute> Routes = BusDeclaration.Routes;
    private static readonly IReadOnlyDictionary<string, ParticipantRights> Rights = RightsGenerator.Generate(Routes);

    public static IEnumerable<object[]> Participants() => BusParticipant.All.Select(p => new object[] { p });

    private static bool Matches(string regex, string name) => Regex.IsMatch(name, regex);

    private static bool IsRawClient(string participant) => participant == BusParticipant.NotificationService;

    /// <summary>A participant's endpoints, each with its <c>_error</c> name, and for a MassTransit one its <c>_skipped</c> name too.</summary>
    private static IEnumerable<string> EndpointsOf(string participant)
    {
        foreach (var endpoint in Routes.SelectMany(r => r.Consumers).Where(c => c.Owner == participant).Select(c => c.Name).Distinct())
        {
            yield return endpoint;
            yield return endpoint + "_error";
            if (!IsRawClient(participant))
            {
                yield return endpoint + "_skipped";
            }
        }
    }

    private static IEnumerable<string> ConsumedExchangesOf(string participant) =>
        Routes.Where(r => r.Consumers.Any(c => c.Owner == participant)).Select(r => r.EntityName).Distinct();

    /// <summary>Every name the broker could hold or an attacker could try.</summary>
    private static IEnumerable<string> Universe() =>
        BusParticipant.All.SelectMany(EndpointsOf)
            .Concat(Routes.Select(r => r.EntityName))
            .Concat(BusParticipant.All.Select(p => p + "_bus_probe"))
            .Concat(["amq.default", "amq.direct", "amq.topic", "unrelated"])
            // Only MassTransit uses _skipped, so a raw client gets no right on that name (feature 039, D2).
            .Append(BusDeclaration.NotificationQueue + "_skipped")
            .Distinct();

    [Theory]
    [MemberData(nameof(Participants))]
    public void Read_matches_only_own_endpoints_consumed_exchanges_and_own_reply_endpoint(string participant)
    {
        // An owner reads its own _error name too, and a MassTransit owner its _skipped name: setting a failed
        // message aside binds <endpoint>_error to the exchange of that name, which needs read on it
        // (feature 030, D8; feature 039, D2).
        var allowed = EndpointsOf(participant)
            .Concat(ConsumedExchangesOf(participant))
            .ToHashSet();
        if (!IsRawClient(participant))
        {
            allowed.Add(participant + "_bus_probe");
        }

        foreach (var name in Universe())
        {
            Assert.True(
                allowed.Contains(name) == Matches(Rights[participant].Read, name),
                $"{participant} read on '{name}': expected {allowed.Contains(name)}");
        }
    }

    [Theory]
    [MemberData(nameof(Participants))]
    public void Configure_never_reaches_another_participants_endpoint(string participant)
    {
        foreach (var other in BusParticipant.All.Where(p => p != participant))
        {
            foreach (var endpoint in EndpointsOf(other))
            {
                Assert.False(Matches(Rights[participant].Configure, endpoint), $"{participant} can configure {other}'s {endpoint}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Participants))]
    public void Configure_reaches_another_participants_reply_endpoint_only_when_serving_its_requests(string participant)
    {
        foreach (var other in BusParticipant.All.Where(p => p != participant))
        {
            var serves = Routes.Any(r => r.Kind == RouteKind.Request && r.Publisher == other
                && r.Consumers.Any(c => c.Owner == participant));

            Assert.Equal(serves, Matches(Rights[participant].Configure, other + "_bus_probe"));
            Assert.Equal(serves, Matches(Rights[participant].Write, other + "_bus_probe"));
            Assert.False(Matches(Rights[participant].Read, other + "_bus_probe"), $"{participant} can read {other}'s replies");
        }
    }

    [Fact]
    public void Only_the_responders_of_the_agent_hosts_requests_can_write_its_reply_endpoint()
    {
        var writers = BusParticipant.All
            .Where(p => p != BusParticipant.AgentHost && Matches(Rights[p].Write, "agent-host_bus_probe"))
            .ToList();

        Assert.Equal([BusParticipant.WorkflowOrchestrator], writers);
    }

    [Fact]
    public void Only_the_domain_services_can_write_the_orchestrators_reply_endpoint()
    {
        var writers = BusParticipant.All
            .Where(p => p != BusParticipant.WorkflowOrchestrator && Matches(Rights[p].Write, "workflow-orchestrator_bus_probe"))
            .Order()
            .ToList();

        Assert.Equal([BusParticipant.InventoryService, BusParticipant.OrderService, BusParticipant.ProductService], writers);
    }

    [Theory]
    [MemberData(nameof(Participants))]
    public void No_regex_is_or_contains_an_unanchored_reply_wildcard(string participant)
    {
        var rights = Rights[participant];
        foreach (var column in new[] { rights.Configure, rights.Write, rights.Read })
        {
            Assert.DoesNotContain(".*_bus_", column);
            Assert.DoesNotContain("(.*", column);
            Assert.DoesNotContain("|.*", column);

            // The only wildcard allowed is the tail of "<participant>_bus_.*".
            var inner = column == "^$" ? "" : column[2..^2];
            foreach (var alternative in inner.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                if (alternative.Contains(".*"))
                {
                    Assert.Matches(@"^[a-z-]+_bus_\.\*$", alternative);
                }
            }
        }
    }

    [Fact]
    public void Every_participant_user_has_no_tags()
    {
        var passwords = BusParticipant.All.ToDictionary(p => p, p => "fake-" + p);
        var json = JsonDocument.Parse(DefinitionsDocument.BuildJson("admin-fake", "admin-fake-password", passwords, Rights)).RootElement;

        foreach (var participant in BusParticipant.All)
        {
            var user = json.GetProperty("users").EnumerateArray().Single(u => u.GetProperty("name").GetString() == participant);
            Assert.Equal("", user.GetProperty("tags").GetString());
        }
    }
}
