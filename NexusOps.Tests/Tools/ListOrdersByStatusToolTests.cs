using NexusOps.AgentHost.Messaging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Tools;
using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;

namespace NexusOps.Tests.Tools;

/// <summary>
/// Feature 037 FR-006 (contracts/order-listing.md): the address the listing tool calls, and the
/// different things it reports for a listing, a refused status and an unavailable service.
/// </summary>
public sealed class ListOrdersByStatusToolTests
{
    private const string Unavailable = "Order service is temporarily unavailable.";

    /// <summary>Records each requested address and answers from <paramref name="respond"/>.</summary>
    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Addresses { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Addresses.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(respond());
        }
    }

    /// <summary>Blocks until the call's token is cancelled.</summary>
    private sealed class BlockingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public List<string> Names { get; } = [];

        public HttpClient CreateClient(string name)
        {
            Names.Add(name);
            return new(handler, disposeHandler: false) { BaseAddress = new Uri("http://stub") };
        }
    }

    // The listing never uses the bus.
    private static OrderTools Tools(HttpMessageHandler handler) =>
        new(new StubFactory(handler), clientFactory: null!, new CallerContext(), Options.Create(new RequestTimeoutOptions()), NullLogger<OrderTools>.Instance);

    private static StubHandler Answering(HttpStatusCode status, string body = "") =>
        new(() => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private const string TwoOrders = """
        {"orders":[
          {"orderId":"ORD-0003","status":"processing","totalAmount":299.99,"refundedAmount":null,"expectedDelivery":"2026-12-27"},
          {"orderId":"ORD-0004","status":"processing","totalAmount":25.00,"refundedAmount":5.00,"expectedDelivery":"2026-12-28"}
        ],"totalCount":2}
        """;

    [Theory]
    [InlineData(null, "/orders")]
    [InlineData("", "/orders")]
    [InlineData("   ", "/orders")]
    [InlineData("processing", "/orders?status=processing")]
    [InlineData("on hold&limit=1", "/orders?status=on%20hold%26limit%3D1")]
    public async Task TheAddress_CarriesTheStatusOnlyWhenOneIsGiven_Escaped(string? status, string expected)
    {
        var handler = Answering(HttpStatusCode.OK, TwoOrders);
        var factory = new StubFactory(handler);
        var tools = new OrderTools(factory, clientFactory: null!, new CallerContext(), Options.Create(new RequestTimeoutOptions()), NullLogger<OrderTools>.Instance);

        await tools.ListOrdersByStatusAsync(status);

        Assert.Equal([expected], handler.Addresses);
        Assert.Equal(["order-service"], factory.Names);
    }

    [Fact]
    public async Task Orders_AreASuccessWithTheListing()
    {
        var result = await Tools(Answering(HttpStatusCode.OK, TwoOrders)).ListOrdersByStatusAsync("processing");

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal(2, result.Data!.TotalCount);
        Assert.Equal(
            [
                new OrderListItem("ORD-0003", "processing", 299.99m, null, new DateOnly(2026, 12, 27)),
                new OrderListItem("ORD-0004", "processing", 25.00m, 5.00m, new DateOnly(2026, 12, 28)),
            ],
            result.Data.Orders);
    }

    [Fact]
    public async Task NoOrders_AreASuccessWithAnEmptyListing()
    {
        var result = await Tools(Answering(HttpStatusCode.OK, """{"orders":[],"totalCount":0}""")).ListOrdersByStatusAsync("refunded");

        Assert.True(result.Success);
        Assert.Empty(result.Data!.Orders);
        Assert.Equal(0, result.Data.TotalCount);
    }

    [Fact]
    public async Task ARefusedStatus_NamesItAndTheValidOnes()
    {
        var result = await Tools(Answering(HttpStatusCode.BadRequest)).ListOrdersByStatusAsync("held");

        Assert.False(result.Success);
        Assert.Null(result.Data);
        Assert.Equal(
            "'held' is not a valid order status. Valid values are: pending, processing, shipped, delivered, delayed, "
            + "cancelled, refunded. Omit the status to list all orders.",
            result.Error);
        Assert.All(OrderStatusNames.All, name => Assert.Contains(name, result.Error));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, "null")]
    public async Task AnyOtherFailure_IsReportedAsUnavailable(HttpStatusCode status, string body)
    {
        var result = await Tools(Answering(status, body)).ListOrdersByStatusAsync();

        Assert.False(result.Success);
        Assert.Equal(Unavailable, result.Error);
    }

    [Fact]
    public async Task AnUnreachableService_IsReportedAsUnavailable()
    {
        var handler = new StubHandler(() => throw new HttpRequestException("connection refused"));

        var result = await Tools(handler).ListOrdersByStatusAsync();

        Assert.Equal(Unavailable, result.Error);
    }

    [Fact]
    public async Task ATimeoutOfTheCallItself_IsReportedAsUnavailable_NotAsTheCallerLeaving()
    {
        var handler = new StubHandler(() => throw new TaskCanceledException("timed out", new TimeoutException()));

        var result = await Tools(handler).ListOrdersByStatusAsync();

        Assert.Equal(Unavailable, result.Error);
    }

    [Fact]
    public async Task ACallerWhoLeaves_PropagatesAsCancellation()
    {
        using var cts = new CancellationTokenSource();
        var call = Tools(new BlockingHandler()).ListOrdersByStatusAsync("shipped", cts.Token);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    [Fact]
    public async Task TheRegisteredTool_HasAnOptionalStatus_AndTheContractsDescription()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient();
        services.AddSingleton<MassTransit.IClientFactory>(_ => null!);
        services.AddToolHandlers(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        var tool = provider.GetRequiredService<IList<AITool>>().OfType<AIFunction>()
            .Single(t => t.Name == ToolNames.ListOrdersByStatus);

        Assert.Equal(ToolNames.ListOrdersByStatusDescription, tool.Description);
        Assert.True(tool.JsonSchema.GetProperty("properties").TryGetProperty("status", out _));
        Assert.False(tool.JsonSchema.TryGetProperty("required", out _));
    }
}
