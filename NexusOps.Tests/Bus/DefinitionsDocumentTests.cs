using System.Text.Json;
using NexusOps.Contracts.Bus;
using NexusOps.Messaging.BusTopology;

namespace NexusOps.Tests.Bus;

/// <summary>The RabbitMQ definitions document the AppHost generates (feature 028, research D6).</summary>
public sealed class DefinitionsDocumentTests
{
    private const string AdminUser = "admin-fake";
    private const string AdminPassword = "admin-fake-password";

    private static readonly IReadOnlyDictionary<string, ParticipantRights> Rights = RightsGenerator.Generate(BusDeclaration.Routes);

    private static readonly IReadOnlyDictionary<string, string> Passwords =
        BusParticipant.All.ToDictionary(p => p, p => "fake-password-for-" + p);

    private static JsonElement Build() =>
        JsonDocument.Parse(DefinitionsDocument.BuildJson(AdminUser, AdminPassword, Passwords, Rights)).RootElement;

    [Fact]
    public void The_json_parses()
    {
        var root = Build();

        Assert.Equal(JsonValueKind.Object, root.ValueKind);
    }

    [Fact]
    public void Users_are_the_admin_and_one_untagged_user_per_participant()
    {
        var users = Build().GetProperty("users").EnumerateArray().ToList();

        Assert.Equal(1 + BusParticipant.All.Count, users.Count);

        var admin = Assert.Single(users, u => u.GetProperty("name").GetString() == AdminUser);
        Assert.Equal("administrator", admin.GetProperty("tags").GetString());
        Assert.Equal(AdminPassword, admin.GetProperty("password").GetString());

        foreach (var participant in BusParticipant.All)
        {
            var user = Assert.Single(users, u => u.GetProperty("name").GetString() == participant);
            Assert.Equal("", user.GetProperty("tags").GetString());
            Assert.Equal(Passwords[participant], user.GetProperty("password").GetString());
        }
    }

    [Fact]
    public void The_default_vhost_is_declared()
    {
        var vhosts = Build().GetProperty("vhosts").EnumerateArray().Select(v => v.GetProperty("name").GetString());

        Assert.Equal(["/"], vhosts);
    }

    [Fact]
    public void Permissions_are_the_admin_everything_and_one_generated_entry_per_participant()
    {
        var permissions = Build().GetProperty("permissions").EnumerateArray().ToList();

        Assert.Equal(1 + BusParticipant.All.Count, permissions.Count);
        Assert.All(permissions, p => Assert.Equal("/", p.GetProperty("vhost").GetString()));

        var admin = Assert.Single(permissions, p => p.GetProperty("user").GetString() == AdminUser);
        Assert.Equal(".*", admin.GetProperty("configure").GetString());
        Assert.Equal(".*", admin.GetProperty("write").GetString());
        Assert.Equal(".*", admin.GetProperty("read").GetString());

        foreach (var participant in BusParticipant.All)
        {
            var entry = Assert.Single(permissions, p => p.GetProperty("user").GetString() == participant);
            Assert.Equal(Rights[participant].Configure, entry.GetProperty("configure").GetString());
            Assert.Equal(Rights[participant].Write, entry.GetProperty("write").GetString());
            Assert.Equal(Rights[participant].Read, entry.GetProperty("read").GetString());
        }
    }

    [Fact]
    public void No_participant_holds_a_wildcard_in_any_column()
    {
        var permissions = Build().GetProperty("permissions").EnumerateArray()
            .Where(p => p.GetProperty("user").GetString() != AdminUser);

        foreach (var entry in permissions)
        {
            foreach (var column in new[] { "configure", "write", "read" })
            {
                Assert.NotEqual(".*", entry.GetProperty(column).GetString());
            }
        }
    }

    [Fact]
    public void The_conf_snippet_loads_the_definitions_file()
    {
        Assert.Equal("load_definitions = /etc/rabbitmq/nexusops-definitions.json", DefinitionsDocument.ConfSnippet);
        Assert.Equal("/etc/rabbitmq/nexusops-definitions.json", DefinitionsDocument.DefinitionsPath);
        Assert.Equal("/etc/rabbitmq/conf.d/20-nexusops-definitions.conf", DefinitionsDocument.ConfPath);
    }

    [Fact]
    public void A_participant_without_a_password_is_refused()
    {
        var incomplete = Passwords.Where(p => p.Key != BusParticipant.AgentHost).ToDictionary(p => p.Key, p => p.Value);

        var error = Assert.Throws<InvalidOperationException>(
            () => DefinitionsDocument.BuildJson(AdminUser, AdminPassword, incomplete, Rights));
        Assert.Contains(BusParticipant.AgentHost, error.Message);
    }
}
