using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using NexusOps.AppHost;
using NexusOps.Contracts.Bus;

namespace NexusOps.Tests.Bus;

/// <summary>
/// The AppHost's bus wiring (feature 028, T021–T023), checked on a bare
/// <c>DistributedApplication.CreateBuilder()</c>: no <c>Build()</c>, no Docker, no DCP, nothing
/// started (F0 verdict, question 6). A stand-in container plays each participant, because the wiring
/// only sees an <see cref="IResourceWithEnvironment"/>.
/// </summary>
public sealed class AppHostBusWiringTests
{
    private const string DefinitionsDirectory = "/etc/rabbitmq/";

    private static (IDistributedApplicationBuilder Builder, IResourceBuilder<RabbitMQServerResource> Rabbit, Dictionary<string, IResourceBuilder<IResourceWithEnvironment>> Participants) Wire()
    {
        var builder = DistributedApplication.CreateBuilder();
        var rabbit = builder.AddRabbitMQ("rabbitmq").WithManagementPlugin().WithDataVolume();

        var participants = BusParticipant.All.ToDictionary(
            name => name,
            name => (IResourceBuilder<IResourceWithEnvironment>)builder.AddContainer(name, "busybox"));

        BusWiring.ConfigureBusIdentities(builder, rabbit, participants);
        return (builder, rabbit, participants);
    }

    /// <summary>The environment a resource would be started with, evaluated as a publish would.</summary>
    private static Dictionary<string, object> EnvironmentOf(IResource resource)
    {
        var environment = new Dictionary<string, object>();
        var context = new EnvironmentCallbackContext(
            new DistributedApplicationExecutionContext(DistributedApplicationOperation.Publish), environment);
        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            annotation.Callback(context);
        }

        return environment;
    }

    public static TheoryData<string> Participants()
    {
        var data = new TheoryData<string>();
        foreach (var participant in BusParticipant.All)
        {
            data.Add(participant);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Participants))]
    public void Each_participant_references_exactly_its_own_connection_string_as_rabbitmq(string participant)
    {
        var (_, _, participants) = Wire();

        var environment = EnvironmentOf(participants[participant].Resource);

        var key = Assert.Single(environment.Keys, k => k.StartsWith("ConnectionStrings__", StringComparison.Ordinal));
        Assert.Equal("ConnectionStrings__rabbitmq", key);

        var reference = Assert.IsType<ConnectionStringReference>(environment[key]);
        Assert.Equal($"rabbitmq-{participant}", reference.Resource.Name);
    }

    [Fact]
    public void No_participant_references_the_rabbitmq_resource_directly()
    {
        var (_, rabbit, participants) = Wire();

        foreach (var (name, participant) in participants)
        {
            foreach (var value in EnvironmentOf(participant.Resource).Values)
            {
                Assert.False(
                    value is ConnectionStringReference reference && ReferenceEquals(reference.Resource, rabbit.Resource),
                    $"{name} references the rabbitmq resource directly.");
            }

            Assert.DoesNotContain(
                participant.Resource.Annotations.OfType<ResourceRelationshipAnnotation>(),
                a => ReferenceEquals(a.Resource, rabbit.Resource));
        }
    }

    [Fact]
    public void Rabbitmq_carries_the_definitions_and_keeps_its_data_volume()
    {
        var (_, rabbit, _) = Wire();

        Assert.Contains(
            rabbit.Resource.Annotations.OfType<ContainerFileSystemCallbackAnnotation>(),
            a => a.DestinationPath == DefinitionsDirectory);
        Assert.NotEmpty(rabbit.Resource.Annotations.OfType<ContainerMountAnnotation>());
    }

    [Fact]
    public void Each_participant_has_a_generated_secret_password_and_a_connection_string_resource()
    {
        var (builder, _, _) = Wire();

        foreach (var participant in BusParticipant.All)
        {
            var password = Assert.Single(
                builder.Resources.OfType<ParameterResource>(), p => p.Name == $"rabbitmq-{participant}-password");
            Assert.True(password.Secret);
            // Persisting wraps the generator in the user-secrets default, so the password survives a restart.
            Assert.Equal("UserSecretsParameterDefault", password.Default?.GetType().Name);

            Assert.Single(builder.Resources.OfType<ConnectionStringResource>(), c => c.Name == $"rabbitmq-{participant}");
        }
    }

    [Fact]
    public void A_missing_participant_is_refused_by_name()
    {
        var builder = DistributedApplication.CreateBuilder();
        var rabbit = builder.AddRabbitMQ("rabbitmq");
        var participants = BusParticipant.All
            .Where(name => name != BusParticipant.ProductService)
            .ToDictionary(
                name => name,
                name => (IResourceBuilder<IResourceWithEnvironment>)builder.AddContainer(name, "busybox"));

        var error = Assert.Throws<InvalidOperationException>(
            () => BusWiring.ConfigureBusIdentities(builder, rabbit, participants));

        Assert.Contains(BusParticipant.ProductService, error.Message);
    }
}
