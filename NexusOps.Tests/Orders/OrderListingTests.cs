using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.OrderService.Data;
using NexusOps.OrderService.Endpoints;
using NexusOps.OrderService.Listing;
using NexusOps.OrderService.Models;

namespace NexusOps.Tests.Orders;

/// <summary>
/// Feature 037 FR-001 to FR-005: <c>GET /orders</c> lists the orders in one status, or all orders,
/// with their current status (contracts/order-listing.md).
/// </summary>
public class OrderListingTests
{
    private static Task<ServiceTestHost> StartAsync(OrderMutationOverlay? overlay = null) =>
        ServiceTestHost.StartAsync(
            services => services
                .AddSingleton<TimeProvider>(FixedTimeProvider.Default)
                .AddSingleton(overlay ?? new OrderMutationOverlay())
                .AddSingleton(new EvaluationFixtureSettings(false)),
            app => app.MapOrderEndpoints());

    private static async Task<OrderListing> ListAsync(ServiceTestHost host, string query = "") =>
        (await host.Client.GetFromJsonAsync<OrderListing>("/orders" + query))!;

    private static string[] Ids(OrderListing listing) => listing.Orders.Select(o => o.OrderId).ToArray();

    private static void Act(OrderMutationOverlay overlay, OrderActionType type, string orderId, decimal? amount)
    {
        var seed = OrderStore.GetOrders(FixedTimeProvider.DefaultToday).Single(o => o.OrderId == orderId);
        Assert.True(overlay.Execute(new ExecuteOrderMutation(Guid.NewGuid(), type, orderId, amount), seed).Answer.Success);
    }

    private static Order Make(int number, OrderStatus status = OrderStatus.Pending) => new()
    {
        OrderId = $"ORD-{number:0000}",
        CustomerId = "CUST-001",
        Status = status,
        TotalAmount = number,
        ExpectedDelivery = FixedTimeProvider.DefaultToday,
        LineItems = []
    };

    [Fact]
    public void TheNames_AreTheEnumsNames_InTheSameOrder() =>
        Assert.Equal(Enum.GetNames<OrderStatus>().Select(n => n.ToLowerInvariant()), OrderStatusNames.All);

    [Theory]
    [InlineData("pending", "ORD-0010")]
    [InlineData("processing", "ORD-0003,ORD-0008")]
    [InlineData("shipped", "ORD-0004,ORD-0005,ORD-0011")]
    [InlineData("delivered", "ORD-0006,ORD-0007")]
    [InlineData("delayed", "ORD-0001,ORD-0002")]
    [InlineData("cancelled", "ORD-0009")]
    [InlineData("refunded", "")]
    public async Task EachStatus_ListsExactlyItsSeedOrders(string status, string expected)
    {
        await using var host = await StartAsync();

        var listing = await ListAsync(host, $"?status={status}");

        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), Ids(listing));
        Assert.Equal(listing.Orders.Length, listing.TotalCount);
        Assert.All(listing.Orders, o => Assert.Equal(status, o.Status));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?status=")]
    [InlineData("?status=%20%20")]
    public async Task WithoutAStatus_AllElevenOrdersAreListed(string query)
    {
        await using var host = await StartAsync();

        var listing = await ListAsync(host, query);

        Assert.Equal(Enumerable.Range(1, 11).Select(i => $"ORD-{i:0000}"), Ids(listing));
        Assert.Equal(11, listing.TotalCount);
        Assert.All(listing.Orders, o => Assert.Contains(o.Status, OrderStatusNames.All));
    }

    [Fact]
    public async Task AnItem_CarriesTheOrdersValues()
    {
        await using var host = await StartAsync();
        var seed = OrderStore.GetOrders(FixedTimeProvider.DefaultToday).Single(o => o.OrderId == "ORD-0003");

        var item = (await ListAsync(host, "?status=processing")).Orders[0];

        Assert.Equal(new OrderListItem("ORD-0003", "processing", seed.TotalAmount, null, seed.ExpectedDelivery), item);
    }

    [Fact]
    public async Task ARefundedOrder_MovesToRefunded_WithTheAmount()
    {
        var overlay = new OrderMutationOverlay();
        await using var host = await StartAsync(overlay);
        Act(overlay, OrderActionType.Refund, "ORD-0004", 10m);

        Assert.DoesNotContain("ORD-0004", Ids(await ListAsync(host, "?status=shipped")));
        var item = Assert.Single((await ListAsync(host, "?status=refunded")).Orders);
        Assert.Equal(("ORD-0004", "refunded", 10m), (item.OrderId, item.Status, item.RefundedAmount));
    }

    [Fact]
    public async Task ACancelledOrder_MovesToCancelled()
    {
        var overlay = new OrderMutationOverlay();
        await using var host = await StartAsync(overlay);
        Act(overlay, OrderActionType.Cancellation, "ORD-0008", null);

        Assert.Equal(["ORD-0003"], Ids(await ListAsync(host, "?status=processing")));
        Assert.Equal(["ORD-0008", "ORD-0009"], Ids(await ListAsync(host, "?status=cancelled")));
    }

    [Theory]
    [InlineData("Processing")]
    [InlineData("PROCESSING")]
    [InlineData("%20processing%20")]
    public async Task CaseAndSpaces_DoNotMatter(string status)
    {
        await using var host = await StartAsync();

        Assert.Equal(["ORD-0003", "ORD-0008"], Ids(await ListAsync(host, $"?status={status}")));
    }

    [Theory]
    [InlineData("on%20hold")]
    [InlineData("1")]
    [InlineData("-1")]
    [InlineData("pending,processing")]
    [InlineData("payment-failed")]
    public async Task AnythingElse_IsRefused_NamingTheValidStatuses(string status)
    {
        await using var host = await StartAsync();

        using var response = await host.Client.GetAsync($"/orders?status={status}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.All(OrderStatusNames.All, name => Assert.Contains(name, body));
    }

    [Fact]
    public async Task TwoStatuses_AreRefused()
    {
        await using var host = await StartAsync();

        using var response = await host.Client.GetAsync("/orders?status=pending&status=shipped");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(51)]
    [InlineData(60)]
    public void AtMostFiftyAreListed_ButAllAreCounted(int count)
    {
        var orders = Enumerable.Range(1, count).Reverse().Select(i => Make(i)).Append(Make(99, OrderStatus.Shipped));

        var listing = OrderListingSelector.Select(orders, OrderStatus.Pending);

        Assert.Equal(count, listing.TotalCount);
        Assert.Equal(Enumerable.Range(1, Math.Min(count, 50)).Select(i => $"ORD-{i:0000}"), Ids(listing));
    }

    [Fact]
    public void NoOrders_GiveAnEmptyListing()
    {
        var listing = OrderListingSelector.Select([], null);

        Assert.Empty(listing.Orders);
        Assert.Equal(0, listing.TotalCount);
    }

    [Fact]
    public async Task TheOtherTwoRoutes_StillAnswerAsBefore()
    {
        await using var host = await StartAsync();

        var anomalies = (await host.Client.GetFromJsonAsync<OrderAnomaly[]>("/orders/anomalies"))!;
        Assert.Contains(anomalies, a => a.OrderId == "ORD-0001");
        Assert.DoesNotContain(anomalies, a => a.OrderId == "ORD-0008");

        var order = (await host.Client.GetFromJsonAsync<OrderSummary>("/orders/ord-0008"))!;
        Assert.Equal(("ORD-0008", "processing"), (order.OrderId, order.Status));

        using var missing = await host.Client.GetAsync("/orders/ORD-9999");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
