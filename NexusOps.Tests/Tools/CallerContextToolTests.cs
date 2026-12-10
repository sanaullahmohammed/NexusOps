using System.Collections.Concurrent;
using MassTransit;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Tools;
using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;

namespace NexusOps.Tests.Tools;

/// <summary>
/// Feature 025 FR-006 (research D8, E4): the two mutation tools attribute a request to the chat
/// turn's authenticated caller, read from <see cref="ICallerContext"/>, and never from anything the
/// model supplies. Runs the real tool list over MassTransit's in-memory transport, with fake consumers
/// standing in for the saga.
/// </summary>
public sealed class CallerContextToolTests : IAsyncDisposable
{
    // The tool schemas at 3a6916d, before the caller moved into ICallerContext. Pinned as literals so
    // neither tool can gain an identity argument the model could fill in.
    private const string RefundSchemaAt3a6916d =
        """{"type":"object","properties":{"orderId":{"type":"string"},"amount":{"type":["number","null"],"default":null},"reason":{"type":["string","null"],"default":null}},"required":["orderId"]}""";
    private const string CancellationSchemaAt3a6916d =
        """{"type":"object","properties":{"orderId":{"type":"string"},"reason":{"type":["string","null"],"default":null}},"required":["orderId"]}""";

    private readonly ConcurrentQueue<object> _received = new();
    private readonly ServiceProvider _provider;
    private readonly ICallerContext _context;
    private readonly AIFunction _refund;
    private readonly AIFunction _cancel;

    public CallerContextToolTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient();
        services.AddSingleton(_received);
        services.AddToolHandlers(new ConfigurationBuilder().Build());
        services.AddMassTransitTestHarness(x =>
        {
            x.AddConsumer<FakeRefundConsumer>();
            x.AddConsumer<FakeCancellationConsumer>();
        });
        _provider = services.BuildServiceProvider(true);
        _provider.GetRequiredService<MassTransit.Testing.ITestHarness>().Start().GetAwaiter().GetResult();

        _context = _provider.GetRequiredService<ICallerContext>();
        var tools = _provider.GetRequiredService<IList<AITool>>().OfType<AIFunction>().ToList();
        _refund = tools.Single(t => t.Name == ToolNames.RequestOrderRefund);
        _cancel = tools.Single(t => t.Name == ToolNames.RequestOrderCancellation);
    }

    public async ValueTask DisposeAsync() => await _provider.DisposeAsync();

    private static AIFunctionArguments Args(params (string Key, object? Value)[] pairs) =>
        new(pairs.ToDictionary(p => p.Key, p => p.Value));

    // AIFunction hands back the result as JSON (enums as names), so read just the two fields we assert on.
    private static (bool Success, string? Error) AsResult(object? raw)
    {
        var json = raw switch
        {
            System.Text.Json.JsonElement e => e,
            ToolResult<OrderActionRequestResult> r => System.Text.Json.JsonSerializer.SerializeToElement(r, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
            _ => throw new InvalidOperationException($"Unexpected tool result {raw?.GetType()}")
        };
        var error = json.TryGetProperty("error", out var err) && err.ValueKind == System.Text.Json.JsonValueKind.String ? err.GetString() : null;
        return (json.GetProperty("success").GetBoolean(), error);
    }

    [Fact]
    public void BothMutationToolSchemas_AreUnchanged_SoNeitherGainsAnIdentityArgument()
    {
        Assert.Equal(RefundSchemaAt3a6916d, _refund.JsonSchema.GetRawText());
        Assert.Equal(CancellationSchemaAt3a6916d, _cancel.JsonSchema.GetRawText());
    }

    [Fact]
    public async Task BothTools_SendTheContextsCaller_AsRequestedBy()
    {
        using (_context.Begin(TestCallers.Alice))
        {
            AsResult(await _refund.InvokeAsync(Args(("orderId", "ORD-0004"), ("amount", 10m))));
            AsResult(await _cancel.InvokeAsync(Args(("orderId", "ORD-0007"))));
        }

        var refund = Assert.Single(_received.OfType<RequestOrderRefund>());
        var cancel = Assert.Single(_received.OfType<RequestOrderCancellation>());
        Assert.True(TestCallers.Alice.IsSameCaller(refund.RequestedBy!));
        Assert.True(TestCallers.Alice.IsSameCaller(cancel.RequestedBy!));
        Assert.Equal("alice", refund.RequestedBy!.DisplayName);
    }

    [Fact]
    public async Task InjectedIdentityArguments_AreIgnored_AndTheContextsCallerStillWins()
    {
        using (_context.Begin(TestCallers.Alice))
        {
            await _refund.InvokeAsync(Args(
                ("orderId", "ORD-0004"), ("requestedBy", TestCallers.Bob), ("nexusops.caller", "bob")));
            await _cancel.InvokeAsync(Args(
                ("orderId", "ORD-0007"), ("requestedBy", TestCallers.Bob), ("nexusops.caller", "bob")));
        }

        Assert.True(TestCallers.Alice.IsSameCaller(Assert.Single(_received.OfType<RequestOrderRefund>()).RequestedBy!));
        Assert.True(TestCallers.Alice.IsSameCaller(Assert.Single(_received.OfType<RequestOrderCancellation>()).RequestedBy!));
    }

    [Fact]
    public async Task WithNoCaller_EachToolFails_AndNothingIsSent()
    {
        Assert.Null(_context.Current);

        var refund = AsResult(await _refund.InvokeAsync(Args(("orderId", "ORD-0004"))));
        var cancel = AsResult(await _cancel.InvokeAsync(Args(("orderId", "ORD-0007"))));

        Assert.False(refund.Success);
        Assert.False(cancel.Success);
        Assert.Equal("The request could not be attributed to a caller, so it was not sent.", refund.Error);
        Assert.Empty(_received);
    }

    [Fact]
    public async Task ConcurrentInvocations_UnderDifferentCallers_EachSendTheirOwn()
    {
        async Task InvokeAs(CallerIdentity caller, string orderId)
        {
            using (_context.Begin(caller))
            {
                await Task.Yield();
                await _refund.InvokeAsync(Args(("orderId", orderId)));
            }
        }

        await Task.WhenAll(InvokeAs(TestCallers.Alice, "ORD-A"), InvokeAs(TestCallers.Bob, "ORD-B"));

        var byOrder = _received.OfType<RequestOrderRefund>().ToDictionary(m => m.OrderId, m => m.RequestedBy!);
        Assert.True(TestCallers.Alice.IsSameCaller(byOrder["ORD-A"]));
        Assert.True(TestCallers.Bob.IsSameCaller(byOrder["ORD-B"]));
    }

    private sealed class FakeRefundConsumer(ConcurrentQueue<object> received) : IConsumer<RequestOrderRefund>
    {
        public async Task Consume(ConsumeContext<RequestOrderRefund> context)
        {
            received.Enqueue(context.Message);
            await context.RespondAsync(new OrderActionRequestResult(
                context.Message.OrderId, OrderActionType.Refund, Guid.NewGuid(), OrderActionStatus.AwaitingApproval, context.Message.Amount));
        }
    }

    private sealed class FakeCancellationConsumer(ConcurrentQueue<object> received) : IConsumer<RequestOrderCancellation>
    {
        public async Task Consume(ConsumeContext<RequestOrderCancellation> context)
        {
            received.Enqueue(context.Message);
            await context.RespondAsync(new OrderActionRequestResult(
                context.Message.OrderId, OrderActionType.Cancellation, Guid.NewGuid(), OrderActionStatus.AwaitingApproval, null));
        }
    }
}
