namespace NexusOps.AppHost;

/// <summary>
/// Per-participant RabbitMQ identities (feature 028, <c>contracts/apphost-provisioning.md</c>): a
/// generated password and a connection string that logs in as that participant alone. It names no
/// message type, so it carries to any domain pack unchanged (Constitution Principle V).
/// </summary>
public static class BusIdentity
{
    /// <summary>The configuration name every service reads its connection string under.</summary>
    public const string ConnectionName = "rabbitmq";

    /// <summary>The name of a participant's generated-password parameter.</summary>
    public static string PasswordParameterName(string participant) => $"rabbitmq-{participant}-password";

    /// <summary>The name of a participant's connection-string resource.</summary>
    public static string ConnectionStringName(string participant) => $"rabbitmq-{participant}";

    /// <summary>
    /// Adds <c>rabbitmq-&lt;participant&gt;-password</c> (generated, no special characters so the URI
    /// needs no escaping, secret, persisted in the AppHost's user secrets) and
    /// <c>rabbitmq-&lt;participant&gt;</c>, <c>amqp://&lt;participant&gt;:{password}@{host:port}</c>.
    /// The password is resolved by Aspire when it builds a project's environment, so it is in no
    /// source file and no log.
    /// </summary>
    public static IResourceBuilder<ConnectionStringResource> AddBusIdentity(
        this IDistributedApplicationBuilder builder,
        IResourceBuilder<RabbitMQServerResource> rabbitmq,
        string participant)
    {
        var password = builder.AddParameter(
            PasswordParameterName(participant),
            new GenerateParameterDefault { MinLength = 24, Special = false },
            secret: true,
            persist: true);

        return builder.AddConnectionString(
            ConnectionStringName(participant),
            ReferenceExpression.Create(
                $"amqp://{participant}:{password}@{rabbitmq.Resource.PrimaryEndpoint.Property(EndpointProperty.HostAndPort)}"));
    }

    /// <summary>
    /// Gives a project its own bus identity, under the connection name every service already reads
    /// (<c>ConnectionStrings:rabbitmq</c>). It adds the reference only: the project keeps its own
    /// <c>WaitFor(rabbitmq)</c> on its typed builder, because <c>WaitFor</c> is not available on the
    /// interface type <see cref="IResourceWithEnvironment"/> (F0 verdict, note 2).
    /// </summary>
    public static IResourceBuilder<T> WithBusIdentity<T>(
        this IResourceBuilder<T> project,
        IResourceBuilder<ConnectionStringResource> identity)
        where T : IResourceWithEnvironment
        => project.WithReference(identity, connectionName: ConnectionName);
}
