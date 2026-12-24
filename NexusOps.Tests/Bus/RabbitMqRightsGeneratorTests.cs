using System.Text;
using System.Text.RegularExpressions;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging.BusTopology;

namespace NexusOps.Tests.Bus;

/// <summary>
/// The generator's mechanics only. The per-story rules live in <c>ExecutionRightsTests</c>,
/// <c>HumanAuthorityRightsTests</c> and <c>IsolationRightsTests</c> (feature 028).
/// </summary>
public sealed class RabbitMqRightsGeneratorTests
{
    private static readonly string SnapshotPath = Path.Combine(
        BusTestPaths.RepositoryRoot, "NexusOps.Tests", "Bus", "Snapshots", "rabbitmq-rights.txt");

    private static IReadOnlyDictionary<string, ParticipantRights> Rights() => RightsGenerator.Generate(BusDeclaration.Routes);

    public static IEnumerable<object[]> Participants() => BusParticipant.All.Select(p => new object[] { p });

    [Theory]
    [MemberData(nameof(Participants))]
    public void Each_column_is_one_anchored_alternation(string participant)
    {
        var rights = Rights()[participant];
        foreach (var column in new[] { rights.Configure, rights.Write, rights.Read })
        {
            Assert.Matches(@"^\^\([^()]+\)\$$", column);
        }
    }

    [Fact]
    public void Literal_names_are_escaped_so_a_dot_matches_only_a_dot()
    {
        var rights = Rights()[BusParticipant.NotificationService];

        Assert.Contains(@"notification-service\.notification-requested", rights.Read);
        Assert.Matches(rights.Read, BusDeclaration.NotificationQueue);
        Assert.DoesNotMatch(rights.Read, "notification-serviceXnotification-requested");
        Assert.DoesNotMatch(rights.Write, "notification-serviceXnotification-requested");
    }

    [Fact]
    public void A_raw_client_gets_the_error_name_of_its_endpoint_but_no_skipped_name()
    {
        var rights = Rights()[BusParticipant.NotificationService];

        foreach (var column in new[] { rights.Configure, rights.Write, rights.Read })
        {
            Assert.Matches(column, BusDeclaration.NotificationQueue + "_error");
            Assert.DoesNotMatch(column, "notification-serviceXnotification-requested_error");
            Assert.DoesNotMatch(column, BusDeclaration.NotificationQueue + "_skipped");
            Assert.DoesNotContain("_bus_", column);
        }
    }

    [Fact]
    public void An_empty_column_is_an_empty_anchored_match()
    {
        // A publisher that consumes nothing has no read right at all.
        var routes = new[]
        {
            new MessageRoute(typeof(NotificationRequested), TrustClass.Execution, BusParticipant.NotificationService,
                RouteKind.Publish, [new ConsumerEndpoint("sink", BusParticipant.OrderService)]),
        };

        var rights = RightsGenerator.Generate(routes)[BusParticipant.NotificationService];

        Assert.Equal("^$", rights.Read);
        Assert.DoesNotMatch(rights.Read, "anything");
        Assert.Matches(rights.Read, "");
        Assert.NotEqual("^$", rights.Write);
    }

    [Fact]
    public void Output_is_deterministic_and_independent_of_route_order()
    {
        var first = Format(Rights());
        var second = Format(Rights());
        var reversed = Format(RightsGenerator.Generate(BusDeclaration.Routes.Reverse().ToList()));

        Assert.Equal(first, second);
        Assert.Equal(first, reversed);
    }

    [Fact]
    public void Every_participant_gets_exactly_one_entry()
    {
        var rights = Rights();

        Assert.Equal(BusParticipant.All.Count, rights.Count);
        Assert.Equal(BusParticipant.All.OrderBy(p => p, StringComparer.Ordinal), rights.Keys.OrderBy(p => p, StringComparer.Ordinal));
    }

    [Fact]
    public void The_generator_knows_no_message_type_by_name()
    {
        // A route over a type the generator has never heard of produces rights for it.
        var routes = new[]
        {
            new MessageRoute(typeof(Uri), TrustClass.Internal, "alpha", RouteKind.Request, [new ConsumerEndpoint("Beta", "beta")]),
        };

        var rights = RightsGenerator.Generate(routes);

        Assert.Matches(rights["alpha"].Write, "System:Uri");
        Assert.Matches(rights["beta"].Read, "System:Uri");
        Assert.Matches(rights["beta"].Write, "alpha_bus_x");
        Assert.DoesNotMatch(rights["alpha"].Write, "beta_bus_x");
    }

    [Fact]
    public void The_full_output_equals_the_checked_in_snapshot()
    {
        var actual = Format(Rights());

        if (Environment.GetEnvironmentVariable("NEXUSOPS_UPDATE_SNAPSHOT") == "1")
        {
            File.WriteAllText(SnapshotPath, actual);
        }

        Assert.True(File.Exists(SnapshotPath), "Missing snapshot " + SnapshotPath + ". Review the output, then create it by running with NEXUSOPS_UPDATE_SNAPSHOT=1.");
        Assert.Equal(File.ReadAllText(SnapshotPath).ReplaceLineEndings("\n"), actual);
    }

    /// <summary>A stable, line-per-column rendering, so a review shows a change in rights as a diff.</summary>
    internal static string Format(IReadOnlyDictionary<string, ParticipantRights> rights)
    {
        var text = new StringBuilder();
        foreach (var (participant, entry) in rights)
        {
            text.Append('[').Append(participant).Append("]\n");
            text.Append("configure: ").Append(entry.Configure).Append('\n');
            text.Append("write:     ").Append(entry.Write).Append('\n');
            text.Append("read:      ").Append(entry.Read).Append('\n');
            text.Append('\n');
        }

        return text.ToString();
    }
}
