using System.Text.Encodings.Web;
using System.Text.Json;

namespace NexusOps.Messaging.BusTopology;

/// <summary>
/// Builds the RabbitMQ definitions document the broker loads at boot (feature 028, research D6): the
/// admin user Aspire's health check needs, one untagged user per participant, vhost <c>/</c> and the
/// permissions. It holds passwords, so it is generated at run time and never written to a tracked file.
/// </summary>
public static class DefinitionsDocument
{
    /// <summary>Where the document sits in the container.</summary>
    public const string DefinitionsPath = "/etc/rabbitmq/nexusops-definitions.json";

    /// <summary>Where the <c>conf.d</c> snippet sits in the container.</summary>
    public const string ConfPath = "/etc/rabbitmq/conf.d/20-nexusops-definitions.conf";

    /// <summary>The <c>conf.d</c> snippet (one line; the writer adds its own trailing newline).</summary>
    public const string ConfSnippet = "load_definitions = " + DefinitionsPath;

    private const string VirtualHost = "/";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <param name="adminUser">Aspire's broker administrator (<c>UserNameParameter</c>); the only user with tags.</param>
    /// <param name="adminPassword">The administrator's password (<c>PasswordParameter</c>).</param>
    /// <param name="participantPasswords">A plaintext password per participant; RabbitMQ hashes it on import.</param>
    /// <param name="rights">The generated permissions, one entry per participant.</param>
    public static string BuildJson(
        string adminUser,
        string adminPassword,
        IReadOnlyDictionary<string, string> participantPasswords,
        IReadOnlyDictionary<string, ParticipantRights> rights)
    {
        foreach (var participant in rights.Keys)
        {
            if (!participantPasswords.ContainsKey(participant))
            {
                throw new InvalidOperationException($"No password was given for bus participant '{participant}'.");
            }
        }

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, WriterOptions))
        {
            json.WriteStartObject();

            json.WriteStartArray("users");
            WriteUser(json, adminUser, adminPassword, "administrator");
            foreach (var participant in rights.Keys)
            {
                WriteUser(json, participant, participantPasswords[participant], "");
            }

            json.WriteEndArray();

            json.WriteStartArray("vhosts");
            json.WriteStartObject();
            json.WriteString("name", VirtualHost);
            json.WriteEndObject();
            json.WriteEndArray();

            json.WriteStartArray("permissions");
            WritePermission(json, adminUser, new ParticipantRights(".*", ".*", ".*"));
            foreach (var (participant, entry) in rights)
            {
                WritePermission(json, participant, entry);
            }

            json.WriteEndArray();

            json.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteUser(Utf8JsonWriter json, string name, string password, string tags)
    {
        json.WriteStartObject();
        json.WriteString("name", name);
        json.WriteString("password", password);
        json.WriteString("tags", tags);
        json.WriteEndObject();
    }

    private static void WritePermission(Utf8JsonWriter json, string user, ParticipantRights rights)
    {
        json.WriteStartObject();
        json.WriteString("user", user);
        json.WriteString("vhost", VirtualHost);
        json.WriteString("configure", rights.Configure);
        json.WriteString("write", rights.Write);
        json.WriteString("read", rights.Read);
        json.WriteEndObject();
    }
}
