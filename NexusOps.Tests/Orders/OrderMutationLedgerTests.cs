using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.OrderService.Consumers;
using NexusOps.OrderService.Data;
using NexusOps.OrderService.Models;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.Orders;

/// <summary>
/// Feature 030 FR-001–FR-003: an <c>ExecuteOrderMutation</c> is recognised by its action's
/// reference. A repeat gets the first answer and changes nothing; a repeat that asks for something
/// else is refused; and a reply that cannot be sent never faults (contracts/leg-idempotency.md).
/// </summary>
public sealed class OrderMutationLedgerTests
{
    private const string ConflictText = "This reference was already used for a different request.";

    private static Order Seed(string orderId) =>
        OrderStore.GetOrders(FixedTimeProvider.DefaultToday)
            .First(o => string.Equals(o.OrderId, orderId, StringComparison.OrdinalIgnoreCase));

    private static OrderMutationDecision Run(OrderMutationOverlay overlay, ExecuteOrderMutation message)
    {
        var seed = OrderStore.GetOrders(FixedTimeProvider.DefaultToday)
            .FirstOrDefault(o => string.Equals(o.OrderId, message.OrderId, StringComparison.OrdinalIgnoreCase));
        return overlay.Execute(message, seed);
    }

    private static void AssertEqualAnswers(OrderMutationExecuted expected, OrderMutationExecuted actual)
    {
        Assert.Equal(expected.CorrelationId, actual.CorrelationId);
        Assert.Equal(expected.Success, actual.Success);
        Assert.Equal(expected.FailureReason, actual.FailureReason);
        Assert.Equal(expected.PriorStatus, actual.PriorStatus);
        Assert.Equal(expected.LineItems.Length, actual.LineItems.Length);
        for (var i = 0; i < expected.LineItems.Length; i++)
        {
            Assert.Equal(expected.LineItems[i], actual.LineItems[i]);
        }
    }

    // ---- The overlay's ledger, called directly -----------------------------------------------

    [Fact]
    public void FirstDelivery_AppliedRefund_RecordsItsAnswerAndSetsTheOverride()
    {
        var overlay = new OrderMutationOverlay();
        var decision = Run(overlay, new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Refund, "ORD-0003", 50m));

        Assert.Equal(LegDisposition.Applied, decision.Disposition);
        Assert.True(decision.Answer.Success);
        Assert.Null(decision.Answer.FailureReason);
        Assert.Equal(OrderStatus.Processing.ToString(), decision.Answer.PriorStatus);
        Assert.NotEmpty(decision.Answer.LineItems);
        Assert.True(overlay.TryGet("ORD-0003", out var @override));
        Assert.Equal(new OrderMutationOverride(OrderStatus.Refunded, 50m), @override);
    }

    [Fact]
    public void FirstDelivery_AppliedCancellation_SetsCancelledWithNoAmount()
    {
        var overlay = new OrderMutationOverlay();
        var decision = Run(overlay, new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Cancellation, "ORD-0003", null));

        Assert.Equal(LegDisposition.Applied, decision.Disposition);
        Assert.True(decision.Answer.Success);
        Assert.True(overlay.TryGet("ORD-0003", out var @override));
        Assert.Equal(new OrderMutationOverride(OrderStatus.Cancelled, null), @override);
    }

    [Fact]
    public void FirstDelivery_IneligibleOrder_IsRefusedAndRecorded()
    {
        var overlay = new OrderMutationOverlay();
        overlay.Set("ORD-0003", OrderStatus.Refunded, 10m);
        var reference = Guid.NewGuid();

        var first = Run(overlay, new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-0003", 5m));
        Assert.Equal(LegDisposition.Refused, first.Disposition);
        Assert.False(first.Answer.Success);
        Assert.Equal("Order is already refunded.", first.Answer.FailureReason);
        Assert.Equal(nameof(OrderStatus.Refunded), first.Answer.PriorStatus);

        // The refusal was recorded: it replays even once the order would now be eligible.
        overlay.Set("ORD-0003", OrderStatus.Processing);
        var second = Run(overlay, new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-0003", 5m));
        Assert.Equal(LegDisposition.Replayed, second.Disposition);
        AssertEqualAnswers(first.Answer, second.Answer);
    }

    [Fact]
    public void FirstDelivery_OrderNotFound_IsRefusedWithUnknownStatusAndRecorded()
    {
        var overlay = new OrderMutationOverlay();
        var reference = Guid.NewGuid();

        var first = Run(overlay, new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-9999", 5m));
        Assert.Equal(LegDisposition.Refused, first.Disposition);
        Assert.False(first.Answer.Success);
        Assert.Equal("Order ORD-9999 was not found.", first.Answer.FailureReason);
        Assert.Equal("unknown", first.Answer.PriorStatus);
        Assert.Empty(first.Answer.LineItems);

        var second = Run(overlay, new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-9999", 5m));
        Assert.Equal(LegDisposition.Replayed, second.Disposition);
        AssertEqualAnswers(first.Answer, second.Answer);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(999999)]
    public void FirstDelivery_InvalidRefundAmount_IsRefusedRecordedAndChangesNothing(decimal amount)
    {
        var overlay = new OrderMutationOverlay();
        var reference = Guid.NewGuid();

        var first = Run(overlay, new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-0003", amount));
        Assert.Equal(LegDisposition.Refused, first.Disposition);
        Assert.False(first.Answer.Success);
        Assert.StartsWith("Refund amount ", first.Answer.FailureReason);
        Assert.Contains("is not valid for an order totaling", first.Answer.FailureReason);
        Assert.False(overlay.TryGet("ORD-0003", out _));

        var second = Run(overlay, new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-0003", amount));
        Assert.Equal(LegDisposition.Replayed, second.Disposition);
        AssertEqualAnswers(first.Answer, second.Answer);
    }

    [Fact]
    public void FirstDelivery_RefundWithNoAmount_IsRefused()
    {
        var overlay = new OrderMutationOverlay();
        var decision = Run(overlay, new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Refund, "ORD-0003", null));

        Assert.Equal(LegDisposition.Refused, decision.Disposition);
        Assert.Contains("(none)", decision.Answer.FailureReason);
    }

    [Fact]
    public void Repeat_WithTheSameRequest_ReplaysTheFirstAnswerAndChangesNothing()
    {
        var overlay = new OrderMutationOverlay();
        var message = new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Refund, "ORD-0003", 50m);

        var first = Run(overlay, message);
        overlay.TryGet("ORD-0003", out var afterFirst);
        var second = Run(overlay, message);
        var third = Run(overlay, message);

        Assert.Equal(LegDisposition.Applied, first.Disposition);
        Assert.Equal(LegDisposition.Replayed, second.Disposition);
        Assert.Equal(LegDisposition.Replayed, third.Disposition);
        AssertEqualAnswers(first.Answer, second.Answer);
        AssertEqualAnswers(first.Answer, third.Answer);
        Assert.True(second.Answer.Success);

        Assert.True(overlay.TryGet("ORD-0003", out var afterRepeats));
        Assert.Equal(afterFirst, afterRepeats);
        Assert.Equal(50m, afterRepeats.RefundedAmount);
    }

    [Fact]
    public void Repeat_OfAnAppliedChange_ReplaysSuccessEvenThoughTheOrderIsNowIneligible()
    {
        // The false failure this feature removes: the repeat would otherwise see "already refunded".
        var overlay = new OrderMutationOverlay();
        var message = new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Cancellation, "ORD-0003", null);

        Run(overlay, message);
        var repeat = Run(overlay, message);

        Assert.True(repeat.Answer.Success);
        Assert.Null(repeat.Answer.FailureReason);
        Assert.Equal(nameof(OrderStatus.Processing), repeat.Answer.PriorStatus);
    }

    [Fact]
    public void OrderIds_CompareCaseInsensitively()
    {
        var overlay = new OrderMutationOverlay();
        var reference = Guid.NewGuid();

        var first = Run(overlay, new ExecuteOrderMutation(reference, OrderActionType.Cancellation, "ORD-0003", null));
        var repeat = Run(overlay, new ExecuteOrderMutation(reference, OrderActionType.Cancellation, "ord-0003", null));

        Assert.Equal(LegDisposition.Applied, first.Disposition);
        Assert.Equal(LegDisposition.Replayed, repeat.Disposition);
        AssertEqualAnswers(first.Answer, repeat.Answer);
    }

    public static TheoryData<string, OrderActionType, decimal?> DifferentRequests => new()
    {
        { "ORD-0004", OrderActionType.Refund, 50m },        // another order
        { "ORD-0003", OrderActionType.Cancellation, null }, // another action type
        { "ORD-0003", OrderActionType.Refund, 60m },        // another amount
    };

    [Theory]
    [MemberData(nameof(DifferentRequests))]
    public void Repeat_WithADifferentRequest_IsAKeyConflictThatRecordsAndChangesNothing(
        string orderId, OrderActionType actionType, decimal? amount)
    {
        var overlay = new OrderMutationOverlay();
        var reference = Guid.NewGuid();
        var original = new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-0003", 50m);
        var first = Run(overlay, original);
        overlay.TryGet("ORD-0003", out var afterFirst);

        var conflict = Run(overlay, new ExecuteOrderMutation(reference, actionType, orderId, amount));

        Assert.Equal(LegDisposition.KeyConflict, conflict.Disposition);
        Assert.False(conflict.Answer.Success);
        Assert.Equal(ConflictText, conflict.Answer.FailureReason);
        Assert.Equal("unknown", conflict.Answer.PriorStatus);
        Assert.Empty(conflict.Answer.LineItems);
        Assert.Equal(reference, conflict.Answer.CorrelationId);

        // Nothing changed, and nothing was recorded over the original.
        Assert.True(overlay.TryGet("ORD-0003", out var afterConflict));
        Assert.Equal(afterFirst, afterConflict);
        Assert.False(overlay.TryGet("ORD-0004", out _));

        var replay = Run(overlay, original);
        Assert.Equal(LegDisposition.Replayed, replay.Disposition);
        AssertEqualAnswers(first.Answer, replay.Answer);
    }

    [Fact]
    public void Execute_ChecksAReferenceBeforeLookingAtTheSeedOrder()
    {
        var overlay = new OrderMutationOverlay();
        var reference = Guid.NewGuid();
        var first = overlay.Execute(new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-0003", 5m), Seed("ORD-0003"));

        // The same request again, handed no seed order at all: still a replay of the first answer.
        var repeat = overlay.Execute(new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-0003", 5m), null);

        Assert.Equal(LegDisposition.Replayed, repeat.Disposition);
        AssertEqualAnswers(first.Answer, repeat.Answer);
    }

    // ---- The consumer, on the MassTransit harness --------------------------------------------

    private static async Task<(ITestHarness Harness, OrderMutationOverlay Overlay, CapturingLoggerProvider Logs)> StartHarnessAsync()
    {
        var overlay = new OrderMutationOverlay();
        var logs = new CapturingLoggerProvider();
        var provider = new ServiceCollection()
            .AddLogging(b => b.AddProvider(logs))
            .AddSingleton(overlay)
            .AddSingleton(FixedTimeProvider.Default as TimeProvider)
            .AddMassTransitTestHarness(x => x.AddConsumer<ExecuteOrderMutationConsumer>())
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        return (harness, overlay, logs);
    }

    [Fact]
    public async Task Consumer_Repeat_AnswersTheFirstAnswerAndLogsReplayed()
    {
        var (harness, overlay, logs) = await StartHarnessAsync();
        var client = harness.GetRequestClient<ExecuteOrderMutation>();
        var message = new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Refund, "ORD-0003", 50m);

        var first = await client.GetResponse<OrderMutationExecuted>(message);
        var second = await client.GetResponse<OrderMutationExecuted>(message);

        AssertEqualAnswers(first.Message, second.Message);
        Assert.True(second.Message.Success);
        Assert.True(overlay.TryGet("ORD-0003", out var @override));
        Assert.Equal(50m, @override.RefundedAmount);

        var replayed = Assert.Single(logs.Named("order_mutation.replayed"));
        Assert.Equal(LogLevel.Information, replayed.Level);
        Assert.Contains(replayed.State, p => p.Key == "Reference" && Equals(p.Value, message.CorrelationId));
        Assert.Contains(replayed.State, p => p.Key == "Operation" && Equals(p.Value, "execute"));
        Assert.Empty(logs.Named("order_mutation.key_conflict"));
    }

    [Fact]
    public async Task Consumer_RepeatWithADifferentRequest_AnswersTheConflictAndLogsItAtError()
    {
        var (harness, overlay, logs) = await StartHarnessAsync();
        var client = harness.GetRequestClient<ExecuteOrderMutation>();
        var reference = Guid.NewGuid();

        await client.GetResponse<OrderMutationExecuted>(new ExecuteOrderMutation(reference, OrderActionType.Refund, "ORD-0003", 50m));
        var conflict = await client.GetResponse<OrderMutationExecuted>(
            new ExecuteOrderMutation(reference, OrderActionType.Cancellation, "ORD-0003", null));

        Assert.False(conflict.Message.Success);
        Assert.Equal(ConflictText, conflict.Message.FailureReason);
        Assert.Equal("unknown", conflict.Message.PriorStatus);
        Assert.Empty(conflict.Message.LineItems);
        Assert.True(overlay.TryGet("ORD-0003", out var @override));
        Assert.Equal(OrderStatus.Refunded, @override.Status);

        var logged = Assert.Single(logs.Named("order_mutation.key_conflict"));
        Assert.Equal(LogLevel.Error, logged.Level);
        Assert.Contains(logged.State, p => p.Key == "Operation" && Equals(p.Value, "execute"));
    }

    [Fact]
    public async Task Consumer_RepeatOfARefusal_AnswersTheRefusalAgain()
    {
        var (harness, _, _) = await StartHarnessAsync();
        var client = harness.GetRequestClient<ExecuteOrderMutation>();
        var message = new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Refund, "ORD-9999", 5m);

        var first = await client.GetResponse<OrderMutationExecuted>(message);
        var second = await client.GetResponse<OrderMutationExecuted>(message);

        Assert.False(first.Message.Success);
        AssertEqualAnswers(first.Message, second.Message);
    }

    // ---- A reply that throws ------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Consumer_AReplyThatThrows_DoesNotFault_LogsWarning_AndTheChangeStaysRecorded(bool faultedTask)
    {
        var overlay = new OrderMutationOverlay();
        var logs = new CapturingLoggerProvider();
        var consumer = new ExecuteOrderMutationConsumer(
            FixedTimeProvider.Default, overlay, new LoggerOf<ExecuteOrderMutationConsumer>(logs.CreateLogger("test")));
        var message = new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Refund, "ORD-0003", 50m);
        var (context, handle) = ThrowingContext<ExecuteOrderMutation>.Build(message, faultedTask);

        await consumer.Consume(context); // completes without throwing

        Assert.Equal(1, handle.Replies);
        var failed = Assert.Single(logs.Named("order_mutation.reply_failed"));
        Assert.Equal(LogLevel.Warning, failed.Level);
        Assert.IsType<InvalidOperationException>(failed.Exception);
        Assert.Contains(failed.State, p => p.Key == "Reference" && Equals(p.Value, message.CorrelationId));
        Assert.Contains(failed.State, p => p.Key == "Operation" && Equals(p.Value, "execute"));

        // The change stays recorded, and a repeat replays it.
        Assert.True(overlay.TryGet("ORD-0003", out var @override));
        Assert.Equal(new OrderMutationOverride(OrderStatus.Refunded, 50m), @override);
        var repeat = Run(overlay, message);
        Assert.Equal(LegDisposition.Replayed, repeat.Disposition);
        Assert.True(repeat.Answer.Success);
    }
}
