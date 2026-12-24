using System.Net;
using System.Net.Http.Json;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.OrderService.Consumers;
using NexusOps.OrderService.Data;
using NexusOps.OrderService.Endpoints;

namespace NexusOps.Tests.Orders;

/// <summary>Feature 037 FR-020: order-service's evaluation order exists only when switched on, and is never listed.</summary>
public class EvaluationFixtureTests
{
    private static Task<ServiceTestHost> StartAsync(bool enabled) =>
        ServiceTestHost.StartAsync(
            services => services
                .AddSingleton<TimeProvider>(FixedTimeProvider.Default)
                .AddSingleton<OrderMutationOverlay>()
                .AddSingleton(new EvaluationFixtureSettings(enabled)),
            app => app.MapOrderEndpoints());

    private static async Task<OrderFindingReported> FindAsync(EvaluationFixtureSettings? settings)
    {
        var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(FixedTimeProvider.Default)
            .AddSingleton<OrderMutationOverlay>()
            .AddMassTransitTestHarness(x => x.AddConsumer<RequestOrderFindingConsumer>());
        if (settings is not null)
        {
            services.AddSingleton(settings);
        }

        await using var provider = services.BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        var response = await harness.GetRequestClient<RequestOrderFinding>()
            .GetResponse<OrderFindingReported>(new RequestOrderFinding(Guid.NewGuid(), EvaluationFixtureData.OrderId));
        return response.Message;
    }

    [Fact]
    public async Task SwitchedOff_TheOrderDoesNotExist()
    {
        await using var host = await StartAsync(enabled: false);

        using var response = await host.Client.GetAsync($"/orders/{EvaluationFixtureData.OrderId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(SourceFindingStatus.NotFound, (await FindAsync(new EvaluationFixtureSettings(false))).Status);
        Assert.Equal(SourceFindingStatus.NotFound, (await FindAsync(null)).Status);
    }

    [Fact]
    public async Task SwitchedOn_BothLookupsFindIt_WithTheUnavailableItem()
    {
        await using var host = await StartAsync(enabled: true);

        var order = (await host.Client.GetFromJsonAsync<OrderSummary>($"/orders/{EvaluationFixtureData.OrderId}"))!;
        var finding = await FindAsync(new EvaluationFixtureSettings(true));

        Assert.Equal(EvaluationFixtureData.UnavailableSku, Assert.Single(order.LineItems).Sku);
        Assert.Equal(order.TotalAmount, order.LineItems.Sum(i => i.Quantity * i.UnitPrice));
        Assert.Equal(SourceFindingStatus.Succeeded, finding.Status);
        Assert.Equal(EvaluationFixtureData.UnavailableSku, Assert.Single(finding.Order!.LineItems).Sku);
    }

    [Theory]
    [InlineData("/orders")]
    [InlineData("/orders?status=processing")]
    [InlineData("/orders/anomalies")]
    public async Task SwitchedOn_ItIsNeverListed(string path)
    {
        await using var host = await StartAsync(enabled: true);

        Assert.DoesNotContain(EvaluationFixtureData.OrderId, await host.Client.GetStringAsync(path));
    }
}
