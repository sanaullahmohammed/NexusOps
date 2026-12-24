using System.Net;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.InventoryService.Consumers;
using NexusOps.InventoryService.Data;
using NexusOps.InventoryService.Endpoints;
using NexusOps.OrderService.Consumers;
using NexusOps.OrderService.Data;
using NexusOps.ProductService.Consumers;
using NexusOps.WorkflowOrchestrator.Messaging;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;
using OI = NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.Inventory;

/// <summary>
/// Feature 037 FR-020: with the evaluation rows switched on, inventory-service reports one item as
/// unavailable, and the investigation of the evaluation order ends incomplete.
/// </summary>
public class EvaluationFixtureTests
{
    private static Task<ServiceTestHost> StartAsync(bool enabled) =>
        ServiceTestHost.StartAsync(
            services => services
                .AddSingleton<InventoryMutationOverlay>()
                .AddSingleton(new EvaluationFixtureSettings(enabled)),
            app => app.MapInventoryEndpoints());

    /// <summary>The real saga, fan-out and three domain consumers, on the in-memory bus.</summary>
    private static async Task<RootCauseInvestigationResult> InvestigateAsync(string orderId, bool enabled)
    {
        await using var provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(FixedTimeProvider.Default)
            .AddSingleton<OrderMutationOverlay>()
            .AddSingleton<InventoryMutationOverlay>()
            .AddSingleton(new EvaluationFixtureSettings(enabled))
            .AddBusReplies(new ConfigurationBuilder().Build())
            .AddOrderInvestigationLifecycle(new ConfigurationBuilder().Build())
            .AddMassTransitTestHarness(x =>
            {
                x.AddSagaStateMachine<OI.OrderInvestigationSaga, OI.OrderInvestigationSagaState>().InMemoryRepository();
                x.AddConsumer<OI.InvestigationFanOutConsumer>();
                x.AddConsumer<RequestOrderFindingConsumer>();
                x.AddConsumer<RequestInventoryFindingConsumer>();
                x.AddConsumer<RequestProductFindingConsumer>();

                // As in production, the saga's publish waits until its row exists (feature 008).
                x.AddConfigureEndpointsCallback((context, _, cfg) => cfg.UseInMemoryOutbox(context));
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        var response = await harness.GetRequestClient<InvestigateOrderRootCause>()
            .GetResponse<RootCauseInvestigationResult>(new InvestigateOrderRootCause(orderId));
        return response.Message;
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    public async Task TheDirectLookup_AgreesWithTheInvestigation(bool enabled, HttpStatusCode expected)
    {
        await using var host = await StartAsync(enabled);

        using var response = await host.Client.GetAsync($"/inventory/{EvaluationFixtureData.UnavailableSku}");

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task SwitchedOn_NoAlertNamesIt_AndOtherItemsAnswerAsBefore()
    {
        await using var host = await StartAsync(enabled: true);

        Assert.DoesNotContain("SKU-EVAL", await host.Client.GetStringAsync("/inventory/alerts"));
        Assert.Contains("SKU-ELEC-001", await host.Client.GetStringAsync("/inventory/SKU-ELEC-001"));
    }

    [Fact]
    public async Task SwitchedOn_TheInvestigationIsIncomplete_AndNamesOnlyInventory()
    {
        var result = await InvestigateAsync(EvaluationFixtureData.OrderId, enabled: true);

        Assert.Equal(InvestigationCompleteness.Degraded, result.Completeness);
        Assert.Equal("inventory", Assert.Single(result.DegradedSources), ignoreCase: true);
        Assert.Equal(EvaluationFixtureData.OrderId, result.Order!.OrderId);
    }

    [Fact]
    public async Task SwitchedOn_AnotherOrdersInvestigationIsStillComplete()
    {
        var result = await InvestigateAsync("ORD-0003", enabled: true);

        Assert.Equal(InvestigationCompleteness.Complete, result.Completeness);
    }
}
