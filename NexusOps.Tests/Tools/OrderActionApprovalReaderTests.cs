using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Services;
using NexusOps.AgentHost.Tools;
using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.Tools;

/// <summary>
/// Feature 037 FR-014, SC-003a (research D3): the pending requests of a turn are read from the typed
/// tool results, never from the agent's text. The framework hands each result over as a
/// <see cref="JsonElement"/> in <see cref="AIJsonUtilities.DefaultOptions"/>, so the tests do too.
/// </summary>
public sealed class OrderActionApprovalReaderTests
{
    private static readonly Guid RefundReference = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301");
    private static readonly Guid CancellationReference = Guid.Parse("8a1c2b3d-1111-2222-3333-444444444444");

    private readonly CapturingLoggerProvider _logs = new();

    private IReadOnlyList<PendingApproval> Read(params ChatMessage[] messages) =>
        new OrderActionApprovalReader(new Logger<OrderActionApprovalReader>(_logs)).Read(messages);

    private static ChatMessage Calls(params (string CallId, string Tool)[] calls) =>
        new(ChatRole.Assistant, [.. calls.Select(c => (AIContent)new FunctionCallContent(c.CallId, c.Tool, new Dictionary<string, object?>()))]);

    private static ChatMessage Results(params (string CallId, object? Result)[] results) =>
        new(ChatRole.Tool, [.. results.Select(r => (AIContent)new FunctionResultContent(r.CallId, r.Result))]);

    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value, AIJsonUtilities.DefaultOptions);

    private static JsonElement Ok(OrderActionType type, string orderId, Guid reference, decimal? amount,
        OrderActionStatus status = OrderActionStatus.AwaitingApproval) =>
        Json(ToolResult<OrderActionRequestResult>.Ok(new(orderId, type, reference, status, amount)));

    [Fact]
    public void ARefund_IsReportedWithTheValuesOfTheToolsResult()
    {
        var pending = Read(
            Calls(("c1", ToolNames.RequestOrderRefund)),
            Results(("c1", Ok(OrderActionType.Refund, "ORD-0004", RefundReference, 25.00m))),
            new ChatMessage(ChatRole.Assistant, "Refunded 999 for ORD-0001, reference 00000000."));

        Assert.Equal(
            [new PendingApproval(RefundReference, "ORD-0004", OrderActionType.Refund, 25.00m, OrderActionStatus.AwaitingApproval)],
            pending);
    }

    [Fact]
    public void ACancellation_HasNoAmount()
    {
        var pending = Read(
            Calls(("c1", ToolNames.RequestOrderCancellation)),
            Results(("c1", Ok(OrderActionType.Cancellation, "ORD-0007", CancellationReference, null))));

        var entry = Assert.Single(pending);
        Assert.Equal(OrderActionType.Cancellation, entry.ActionType);
        Assert.Null(entry.Amount);
    }

    [Fact]
    public void TwoRequestsInOneTurn_AreListedInTheSequenceOfTheCalls()
    {
        // The results arrive the other way round; the calls decide.
        var pending = Read(
            Calls(("c1", ToolNames.RequestOrderCancellation), ("c2", ToolNames.RequestOrderRefund)),
            Results(
                ("c2", Ok(OrderActionType.Refund, "ORD-0004", RefundReference, 25m)),
                ("c1", Ok(OrderActionType.Cancellation, "ORD-0007", CancellationReference, null))));

        Assert.Equal([CancellationReference, RefundReference], pending.Select(p => p.Reference));
    }

    [Fact]
    public void ARepeatedCallId_InALaterRound_PairsWithItsOwnResult()
    {
        var pending = Read(
            Calls(("c1", ToolNames.GetOrderDetails)),
            Results(("c1", Json(new { success = true, data = (object?)null }))),
            Calls(("c1", ToolNames.RequestOrderRefund)),
            Results(("c1", Ok(OrderActionType.Refund, "ORD-0004", RefundReference, 25m))));

        Assert.Equal(RefundReference, Assert.Single(pending).Reference);
    }

    [Fact]
    public void AFailedRequest_HasNoEntry_AndIsNotAWarning()
    {
        var failed = Json(ToolResult<OrderActionRequestResult>.Fail("Order ORD-9998 was not found. No refund request was created."));
        var threw = new FunctionResultContent("c2", "Error: Function failed.") { Exception = new InvalidOperationException("boom") };

        var pending = Read(
            Calls(("c1", ToolNames.RequestOrderRefund), ("c2", ToolNames.RequestOrderCancellation)),
            Results(("c1", failed)),
            new ChatMessage(ChatRole.Tool, [threw]));

        Assert.Empty(pending);
        Assert.Empty(_logs.Entries);
    }

    [Fact]
    public void ARequestInAnotherStatus_HasNoEntry()
    {
        var pending = Read(
            Calls(("c1", ToolNames.RequestOrderRefund)),
            Results(("c1", Ok(OrderActionType.Refund, "ORD-0004", RefundReference, 25m, OrderActionStatus.NotFound))));

        Assert.Empty(pending);
    }

    [Fact]
    public void AReadTool_WithAResultOfTheSameShape_IsIgnored()
    {
        var pending = Read(
            Calls(("c1", ToolNames.GetOrderDetails)),
            Results(("c1", Ok(OrderActionType.Refund, "ORD-0004", RefundReference, 25m))));

        Assert.Empty(pending);
        Assert.Empty(_logs.Entries);
    }

    [Fact]
    public void ACallWithoutAResult_HasNoEntry()
    {
        Assert.Empty(Read(Calls(("c1", ToolNames.RequestOrderRefund))));
    }

    public static TheoryData<string> UnreadableResults => new()
    {
        "text", "number", "array", "no-success-and-no-error", "success-without-data", "success-without-reference",
        "wrong-types", "not-json"
    };

    [Theory]
    [MemberData(nameof(UnreadableResults))]
    public void AnUnreadableResult_HasNoEntry_AndOneWarningWithoutItsContent(string kind)
    {
        const string Secret = "secret-content";
        object? result = kind switch
        {
            "text" => Json($"{Secret}"),
            "number" => Json(42),
            "array" => Json(new[] { Secret }),
            "no-success-and-no-error" => Json(new { note = Secret }),
            "success-without-data" => Json(new { success = true, error = Secret }),
            "success-without-reference" => Json(new { success = true, data = new { orderId = Secret } }),
            "wrong-types" => Json(new { success = Secret }),
            _ => Secret
        };

        var pending = Read(Calls(("c1", ToolNames.RequestOrderRefund)), Results(("c1", result)));

        Assert.Empty(pending);
        var warning = Assert.Single(_logs.Entries);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.StartsWith("chat.pending_approval_unreadable", warning.Message);
        Assert.DoesNotContain(Secret, warning.Message);
        Assert.DoesNotContain(warning.State, p => p.Value?.ToString()?.Contains(Secret) == true);
        Assert.Null(warning.Exception);
    }

    [Theory]
    [InlineData(ToolNames.RequestOrderRefund, OrderActionType.Refund)]
    [InlineData(ToolNames.RequestOrderCancellation, OrderActionType.Cancellation)]
    public async Task TheResultOfTheRealTool_IsReadable(string toolName, OrderActionType type)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient();
        services.AddToolHandlers(new ConfigurationBuilder().Build());
        services.AddMassTransitTestHarness(x => x.AddConsumer<FakeRequestConsumer>());
        await using var provider = services.BuildServiceProvider(true);
        await provider.GetRequiredService<MassTransit.Testing.ITestHarness>().Start();

        var tool = provider.GetRequiredService<IList<AITool>>().OfType<AIFunction>().Single(t => t.Name == toolName);
        object? result;
        using (provider.GetRequiredService<ICallerContext>().Begin(TestCallers.Alice))
        {
            result = await tool.InvokeAsync(new AIFunctionArguments { ["orderId"] = "ORD-0004" });
        }

        var reader = provider.GetRequiredService<IPendingApprovalReader>();
        var entry = Assert.Single(reader.Read([Calls(("c1", toolName)), Results(("c1", result))]));

        Assert.Equal("ORD-0004", entry.OrderId);
        Assert.Equal(type, entry.ActionType);
        Assert.Equal(FakeRequestConsumer.Reference, entry.Reference);
        Assert.Equal(OrderActionStatus.AwaitingApproval, entry.Status);
    }

    private sealed class FakeRequestConsumer : IConsumer<RequestOrderRefund>, IConsumer<RequestOrderCancellation>
    {
        public static readonly Guid Reference = Guid.Parse("5d9a1111-2222-3333-4444-555566667777");

        public Task Consume(ConsumeContext<RequestOrderRefund> context) => context.RespondAsync(
            new OrderActionRequestResult(context.Message.OrderId, OrderActionType.Refund, Reference, OrderActionStatus.AwaitingApproval, 25m));

        public Task Consume(ConsumeContext<RequestOrderCancellation> context) => context.RespondAsync(
            new OrderActionRequestResult(context.Message.OrderId, OrderActionType.Cancellation, Reference, OrderActionStatus.AwaitingApproval, null));
    }
}
