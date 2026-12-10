using NexusOps.Contracts.Bus;
using NexusOps.Messaging.BusTopology;

namespace NexusOps.AppHost;

/// <summary>
/// The AppHost's whole bus wiring in one method (feature 028, T022), called by <c>AppHost.cs</c> and
/// by <c>AppHostBusWiringTests</c> on a bare builder. It holds no message type name: the rights come
/// from <see cref="BusDeclaration"/>, the participants from <see cref="BusParticipant.All"/>.
/// </summary>
public static class BusWiring
{
    /// <summary>The directory in the broker container the definitions are placed under.</summary>
    public const string BrokerConfigDirectory = "/etc/rabbitmq/";

    /// <summary>
    /// Creates an identity for every participant, hands each participant's resource its own
    /// connection string as <c>ConnectionStrings:rabbitmq</c>, and attaches the generated users and
    /// permissions to <paramref name="rabbitmq"/>.
    /// </summary>
    /// <param name="participants">One resource per <see cref="BusParticipant.All"/> entry, by participant name.</param>
    public static void ConfigureBusIdentities(
        IDistributedApplicationBuilder builder,
        IResourceBuilder<RabbitMQServerResource> rabbitmq,
        IReadOnlyDictionary<string, IResourceBuilder<IResourceWithEnvironment>> participants)
    {
        foreach (var participant in BusParticipant.All)
        {
            if (!participants.ContainsKey(participant))
            {
                throw new InvalidOperationException(
                    $"No resource was given for bus participant '{participant}'; every participant needs its own bus identity.");
            }
        }

        var passwords = new Dictionary<string, ParameterResource>(StringComparer.Ordinal);
        foreach (var participant in BusParticipant.All)
        {
            var identity = builder.AddBusIdentity(rabbitmq, participant);
            participants[participant].WithBusIdentity(identity);
            passwords[participant] = builder.Resources.OfType<ParameterResource>()
                .Single(p => p.Name == BusIdentity.PasswordParameterName(participant));
        }

        rabbitmq.WithBusDefinitions(passwords);
    }

    /// <summary>
    /// Places the definitions document and the <c>conf.d</c> snippet that loads it in the broker
    /// container. The callback runs each time the container is created, so passwords are read from
    /// their parameters then and are never in a file in the repository (F0 verdict, questions 1 and 3).
    /// </summary>
    private static IResourceBuilder<RabbitMQServerResource> WithBusDefinitions(
        this IResourceBuilder<RabbitMQServerResource> rabbitmq,
        IReadOnlyDictionary<string, ParameterResource> participantPasswords)
    {
        var server = rabbitmq.Resource;
        var rights = RightsGenerator.Generate(BusDeclaration.Routes);

        return rabbitmq.WithContainerFiles(BrokerConfigDirectory, async (_, cancellationToken) =>
        {
            // UserNameParameter is null unless the AppHost sets one; UserNameReference then gives
            // "guest", the user Aspire's health check and the operator use (F0 verdict, question 1).
            var adminUser = await server.UserNameReference.GetValueAsync(cancellationToken) ?? "guest";
            var adminPassword = await server.PasswordParameter.GetValueAsync(cancellationToken)
                ?? throw new InvalidOperationException("The RabbitMQ administrator password has no value.");

            var passwords = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (participant, parameter) in participantPasswords)
            {
                passwords[participant] = await parameter.GetValueAsync(cancellationToken)
                    ?? throw new InvalidOperationException($"The bus password of '{participant}' has no value.");
            }

            var definitions = DefinitionsDocument.BuildJson(adminUser, adminPassword, passwords, rights);

            return new ContainerFileSystemItem[]
            {
                new ContainerDirectory
                {
                    Name = "conf.d",
                    Entries =
                    [
                        new ContainerFile
                        {
                            Name = Path.GetFileName(DefinitionsDocument.ConfPath),
                            Contents = DefinitionsDocument.ConfSnippet + "\n",
                        },
                    ],
                },
                new ContainerFile
                {
                    Name = Path.GetFileName(DefinitionsDocument.DefinitionsPath),
                    Contents = definitions,
                },
            };
        });
    }
}
