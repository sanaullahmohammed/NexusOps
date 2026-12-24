using MassTransit;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Tools;
using NexusOps.Contracts;

namespace NexusOps.Tests.Tools;

/// <summary>
/// Feature 032 (FR-015): listing what waits for approval is an endpoint for approvers and not a tool of
/// the agent, so the tool list holds exactly the ten names of <see cref="ToolNames"/>. Feature 037
/// (FR-007, FR-015): the default instructions name each of them and route the listing of orders.
/// </summary>
public sealed class AgentToolListTests
{
    [Fact]
    public async Task TheRegisteredToolList_HoldsExactlyTheTenToolNames()
    {
        var names = await RegisteredNamesAsync();

        string[] expected =
        [
            ToolNames.InvestigateOrderAnomaly, ToolNames.GetOrderDetails, ToolNames.ListOrdersByStatus,
            ToolNames.GetInventoryAlerts, ToolNames.GetInventoryLevel, ToolNames.GetProductDetails,
            ToolNames.ListProductsByCategory, ToolNames.InvestigateOrderRootCause, ToolNames.RequestOrderRefund,
            ToolNames.RequestOrderCancellation
        ];
        Assert.Equal(expected.Order().ToArray(), names);
    }

    [Fact]
    public async Task TheDefaultInstructions_NameEveryRegisteredTool()
    {
        var instructions = new AzureAIOptions().AgentInstructions;

        var names = await RegisteredNamesAsync();

        Assert.All(names, name => Assert.Contains($"`{name}`", instructions));
    }

    [Fact]
    public void TheDefaultInstructions_RouteTheListingOfOrders()
    {
        var instructions = new AzureAIOptions().AgentInstructions;

        Assert.Contains(
            "Which orders are pending, processing, shipped, delivered, cancelled, or refunded; or all orders → Tool: `list_orders_by_status`",
            instructions);
        Assert.Contains(
            "Which orders are delayed, missing, have a failed payment, or have a problem → Tool: `investigate_order_anomaly`",
            instructions);
        Assert.Contains("status of a specific known order by ID, with NO \"why\" being asked → Tool: `get_order_details`", instructions);
        Assert.Matches(@"Explain WHY one specific, named order is .*→ Tool: `investigate_order_root_cause`", instructions);
        Assert.Contains("If the question names several statuses, call `list_orders_by_status` once for each.", instructions);
        Assert.Contains("If `totalCount` is higher than the number of listed orders, say that the list is not complete.", instructions);
    }

    [Fact]
    public void TheDefaultInstructions_MakeTheAgentSayWhichReadingItChose()
    {
        var instructions = new AzureAIOptions().AgentInstructions;

        Assert.Contains(
            "If a question can be read in two ways, use the read-only tool with the smallest scope and say which reading you chose.",
            instructions);
        Assert.Contains("An unclear question is never a reason to request a refund or a cancellation.", instructions);
    }

    private static async Task<string[]> RegisteredNamesAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient();
        services.AddMassTransitTestHarness(_ => { });
        services.AddToolHandlers(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider(true);

        return provider.GetRequiredService<IList<AITool>>().Select(t => t.Name).Order().ToArray();
    }
}
