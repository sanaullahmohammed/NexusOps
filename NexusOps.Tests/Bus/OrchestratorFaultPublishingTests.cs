using System.Reflection;
using MassTransit;
using MassTransit.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.WorkflowOrchestrator.Messaging;

namespace NexusOps.Tests.Bus;

/// <summary>
/// Feature 030 (user story 5, research D8): the orchestrator's receive endpoints do not publish
/// <c>Fault&lt;T&gt;</c> events, because no participant may configure those exchanges and a refused
/// declare makes a failed message loop instead of reaching <c>_error</c>. MassTransit exposes no
/// offline view of an endpoint's setting, so the setting lives in one method that is tested on a
/// recording configurator, and the registration is checked to call it.
/// </summary>
public class OrchestratorFaultPublishingTests
{
    /// <summary>Records every property set on an <see cref="IReceiveEndpointConfigurator"/>.</summary>
    public class Recorder : DispatchProxy
    {
        public Dictionary<string, object?> Sets { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name.StartsWith("set_", StringComparison.Ordinal))
                Sets[targetMethod.Name[4..]] = args![0];
            return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void)
                ? Activator.CreateInstance(targetMethod.ReturnType) : null;
        }
    }

    private static (IReceiveEndpointConfigurator Endpoint, Recorder Recorder) NewEndpoint()
    {
        var endpoint = DispatchProxy.Create<IReceiveEndpointConfigurator, Recorder>();
        return (endpoint, (Recorder)(object)endpoint);
    }

    [Fact]
    public void The_method_turns_fault_publishing_off()
    {
        var (endpoint, recorder) = NewEndpoint();

        WorkflowOrchestratorBus.DisableFaultPublishing(endpoint);

        Assert.Equal(false, recorder.Sets["PublishFaults"]);
    }

    [Theory]
    [InlineData("OrderActionExecution")]
    [InlineData("PendingOrderActions")]
    public void The_registration_includes_the_endpoint_callback_and_it_turns_fault_publishing_off(string endpointName)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://dummy:dummy@localhost:5672" })
            .Build();
        var services = new ServiceCollection();
        services.AddWorkflowOrchestratorBus(configuration);

        // MassTransit binds the callbacks to its bus: Bind<IBus, IConfigureReceiveEndpoint>.
        Assert.Contains(services, d => d.ServiceType == typeof(Bind<IBus, IConfigureReceiveEndpoint>));

        using var provider = services.BuildServiceProvider();
        var configurators = new[] { provider.GetRequiredService<Bind<IBus, IConfigureReceiveEndpoint>>().Value };

        var (endpoint, recorder) = NewEndpoint();
        foreach (var configurator in configurators) configurator.Configure(endpointName, endpoint);

        Assert.Equal(false, recorder.Sets["PublishFaults"]);
    }

    [Fact]
    public void Both_manual_saga_endpoints_set_it_explicitly()
    {
        // The callback does not reach a manual ReceiveEndpoint (research E8), so each block calls the method.
        var source = File.ReadAllText(Path.Combine(FindRoot(), "NexusOps.WorkflowOrchestrator", "Messaging", "WorkflowOrchestratorBus.cs"));
        foreach (var endpoint in new[] { "OrderActionSagaState", "OrderInvestigationSagaState" })
        {
            var start = source.IndexOf($"cfg.ReceiveEndpoint(\"{endpoint}\"", StringComparison.Ordinal);
            Assert.True(start >= 0, $"{endpoint} endpoint block not found");
            var end = source.IndexOf("});", start, StringComparison.Ordinal);
            Assert.Contains("DisableFaultPublishing(e)", source[start..end]);
        }
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NexusOps.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
