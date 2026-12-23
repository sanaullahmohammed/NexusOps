using MassTransit;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.AgentHost.Tools;
using NexusOps.Contracts;

namespace NexusOps.Tests.Tools;

/// <summary>
/// Feature 032 (FR-015): listing what waits for approval is an endpoint for approvers and not a tool of
/// the agent, so the tool list holds exactly the nine names of <see cref="ToolNames"/>.
/// </summary>
public sealed class AgentToolListTests
{
    [Fact]
    public async Task TheRegisteredToolList_HoldsExactlyTheNineToolNames()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient();
        services.AddMassTransitTestHarness(_ => { });
        services.AddToolHandlers(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider(true);

        var names = provider.GetRequiredService<IList<AITool>>().Select(t => t.Name).Order().ToArray();

        string[] expected =
        [
            ToolNames.InvestigateOrderAnomaly, ToolNames.GetOrderDetails, ToolNames.GetInventoryAlerts,
            ToolNames.GetInventoryLevel, ToolNames.GetProductDetails, ToolNames.ListProductsByCategory,
            ToolNames.InvestigateOrderRootCause, ToolNames.RequestOrderRefund, ToolNames.RequestOrderCancellation
        ];
        Assert.Equal(expected.Order().ToArray(), names);
    }
}
