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
/// Feature 030 FR-006–FR-008, SC-004: one test per row of the reversal table in
/// contracts/leg-idempotency.md. A reversal undoes only the change recorded for its reference, and
/// refuses anything else, saying why. Each test asserts <c>Success</c>, <c>FailureReason</c>, the
/// order's override afterwards and the log.
/// </summary>
public sealed class CompensateOrderMutationConsumerTests
{
    private const string ConflictText = "This reference was already used for a different request.";

    private sealed class Rig(ITestHarness harness, OrderMutationOverlay overlay, CapturingLoggerProvider logs)
    {
        public ITestHarness Harness { get; } = harness;
        public OrderMutationOverlay Overlay { get; } = overlay;
        public CapturingLoggerProvider Logs { get; } = logs;

        public async Task<OrderMutationExecuted> ExecuteAsync(ExecuteOrderMutation message) =>
            (await Harness.GetRequestClient<ExecuteOrderMutation>().GetResponse<OrderMutationExecuted>(message)).Message;

        public async Task<OrderMutationCompensated> CompensateAsync(CompensateOrderMutation message) =>
            (await Harness.GetRequestClient<CompensateOrderMutation>().GetResponse<OrderMutationCompensated>(message)).Message;

        public OrderMutationOverride? Current => Overlay.TryGet("ORD-0003", out var o) ? o : null;
    }

    private static async Task<Rig> StartAsync()
    {
        var overlay = new OrderMutationOverlay();
        var logs = new CapturingLoggerProvider();
        var provider = new ServiceCollection()
            .AddLogging(b => b.AddProvider(logs))
            .AddSingleton(overlay)
            .AddSingleton(FixedTimeProvider.Default as TimeProvider)
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<ExecuteOrderMutationConsumer>();
                x.AddConsumer<CompensateOrderMutationConsumer>();
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        return new Rig(harness, overlay, logs);
    }

    private static ExecuteOrderMutation Cancel(Guid reference, string orderId = "ORD-0003") =>
        new(reference, OrderActionType.Cancellation, orderId, null);

    private static ExecuteOrderMutation Refund(Guid reference, decimal amount = 50m) =>
        new(reference, OrderActionType.Refund, "ORD-0003", amount);

    private static CapturingLoggerProvider.Entry Single(CapturingLoggerProvider logs, string name, LogLevel level)
    {
        var entry = Assert.Single(logs.Named(name));
        Assert.Equal(level, entry.Level);
        return entry;
    }

    // ---- Row 8 ---------------------------------------------------------------------------------

    [Fact]
    public async Task Row8_ACancellationsReversal_RemovesTheEntryThereWasNone()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        var executed = await rig.ExecuteAsync(Cancel(reference));
        Assert.Equal(OrderStatus.Cancelled, rig.Current!.Status);

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", executed.PriorStatus));

        Assert.True(answer.Success);
        Assert.Null(answer.FailureReason);
        Assert.Null(rig.Current);
        Assert.Empty(rig.Logs.Named("order_mutation."));
    }

    [Fact]
    public async Task Row8_ACancellationsReversal_RestoresThePriorOverrideExactly()
    {
        var rig = await StartAsync();
        rig.Overlay.Set("ORD-0003", OrderStatus.Delayed);
        var reference = Guid.NewGuid();
        var executed = await rig.ExecuteAsync(Cancel(reference));
        Assert.Equal("Delayed", executed.PriorStatus);

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", executed.PriorStatus));

        Assert.True(answer.Success);
        Assert.Equal(new OrderMutationOverride(OrderStatus.Delayed, null), rig.Current);
    }

    [Fact]
    public async Task Row8_ARefundsReversal_AlsoRestoresTheRefundedAmountToTheSeeds()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        var executed = await rig.ExecuteAsync(Refund(reference));
        Assert.Equal(50m, rig.Current!.RefundedAmount);

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", executed.PriorStatus));

        Assert.True(answer.Success);
        Assert.Null(rig.Current);

        var seed = OrderStore.GetOrders(FixedTimeProvider.DefaultToday).First(o => o.OrderId == "ORD-0003");
        var shown = seed.ApplyOverlay(rig.Overlay);
        Assert.Equal(seed.Status, shown.Status);
        Assert.Equal(seed.RefundedAmount, shown.RefundedAmount);
    }

    [Fact]
    public async Task Row8_TheStatusNameComparesCaseInsensitively()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        await rig.ExecuteAsync(Cancel(reference));

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ord-0003", "processing"));

        Assert.True(answer.Success);
        Assert.Null(rig.Current);
    }

    // ---- Rows 3-7 ------------------------------------------------------------------------------

    [Fact]
    public async Task Row3_AnUnknownReference_IsRefusedAndChangesNothing()
    {
        var rig = await StartAsync();
        rig.Overlay.Set("ORD-0003", OrderStatus.Cancelled);

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(Guid.NewGuid(), "ORD-0003", "Processing"));

        Assert.False(answer.Success);
        Assert.Equal("No change is recorded for this reference.", answer.FailureReason);
        Assert.Equal(new OrderMutationOverride(OrderStatus.Cancelled, null), rig.Current);
        var logged = Single(rig.Logs, "order_mutation.compensation_refused", LogLevel.Warning);
        Assert.Contains(logged.State, p => p.Key == "Refusal" && Equals(p.Value, "unknown_reference"));
    }

    [Fact]
    public async Task Row3_ARepeatedUnknownReference_DecidesAgainAndGetsTheSameAnswer()
    {
        var rig = await StartAsync();
        var message = new CompensateOrderMutation(Guid.NewGuid(), "ORD-0003", "Processing");

        var first = await rig.CompensateAsync(message);
        var second = await rig.CompensateAsync(message);

        Assert.Equal(first, second);
        Assert.Equal(2, rig.Logs.Named("order_mutation.compensation_refused").Count());
        Assert.Empty(rig.Logs.Named("order_mutation.replayed"));
    }

    [Fact]
    public async Task Row4_AnotherOrder_IsRefusedAndChangesNothing()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        await rig.ExecuteAsync(Cancel(reference));
        rig.Overlay.Set("ORD-0004", OrderStatus.Cancelled);

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0004", "Shipped"));

        Assert.False(answer.Success);
        Assert.Equal("This reference changed a different order.", answer.FailureReason);
        Assert.Equal(OrderStatus.Cancelled, rig.Current!.Status);
        Assert.True(rig.Overlay.TryGet("ORD-0004", out var other));
        Assert.Equal(OrderStatus.Cancelled, other.Status);
        var logged = Single(rig.Logs, "order_mutation.compensation_refused", LogLevel.Warning);
        Assert.Contains(logged.State, p => p.Key == "Refusal" && Equals(p.Value, "different_order"));
    }

    [Fact]
    public async Task Row5_ARecordedRefusal_MeansNothingWasApplied()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        rig.Overlay.Set("ORD-0003", OrderStatus.Refunded, 10m);
        var refused = await rig.ExecuteAsync(Refund(reference));
        Assert.False(refused.Success);

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", refused.PriorStatus));

        Assert.False(answer.Success);
        Assert.Equal("Nothing was applied for this reference.", answer.FailureReason);
        Assert.Equal(new OrderMutationOverride(OrderStatus.Refunded, 10m), rig.Current);
        var logged = Single(rig.Logs, "order_mutation.compensation_refused", LogLevel.Warning);
        Assert.Contains(logged.State, p => p.Key == "Refusal" && Equals(p.Value, "nothing_applied"));
    }

    [Theory]
    [InlineData("6")]
    [InlineData("Delivered")]
    [InlineData("")]
    public async Task Row6_AStatusThatIsNotThePriorOne_IsAMismatchLoggedAtError(string revertTo)
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        await rig.ExecuteAsync(Cancel(reference));

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", revertTo));

        Assert.False(answer.Success);
        Assert.Equal("The requested status does not match the status before this change.", answer.FailureReason);
        Assert.Equal(new OrderMutationOverride(OrderStatus.Cancelled, null), rig.Current);
        Single(rig.Logs, "order_mutation.compensation_mismatch", LogLevel.Error);
    }

    [Fact]
    public async Task Row7_AnOrderChangedSince_IsNotReverted()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        var executed = await rig.ExecuteAsync(Cancel(reference));
        rig.Overlay.Set("ORD-0003", OrderStatus.Refunded, 20m); // moved on since the cancellation

        var answer = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", executed.PriorStatus));

        Assert.False(answer.Success);
        Assert.Equal("The order has changed since this action; it was not reverted.", answer.FailureReason);
        Assert.Equal(new OrderMutationOverride(OrderStatus.Refunded, 20m), rig.Current);
        var logged = Single(rig.Logs, "order_mutation.compensation_refused", LogLevel.Warning);
        Assert.Contains(logged.State, p => p.Key == "Refusal" && Equals(p.Value, "order_moved_on"));
    }

    [Fact]
    public async Task Row1_AReversalAnsweredBeforeAnotherActionChangedTheOrder_StillReplaysItsFirstAnswer()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        var executed = await rig.ExecuteAsync(Refund(reference));
        var first = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", executed.PriorStatus));
        Assert.True(first.Success);

        // Another action changes the order after the reversal; the first reversal's answer is
        // replayed without looking at the order again.
        var otherReference = Guid.NewGuid();
        await rig.ExecuteAsync(Cancel(otherReference));
        var late = await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", executed.PriorStatus));

        Assert.True(late.Success); // the first reversal's stored answer, replayed
        Assert.Equal(OrderStatus.Cancelled, rig.Current!.Status);
    }

    // ---- Rows 1-2 ------------------------------------------------------------------------------

    [Fact]
    public async Task Row1_ARepeatedReversal_ReplaysTheFirstAnswer()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        var executed = await rig.ExecuteAsync(Cancel(reference));
        var message = new CompensateOrderMutation(reference, "ORD-0003", executed.PriorStatus);

        var first = await rig.CompensateAsync(message);
        // Someone cancels the order again in between: the replay must not look at it.
        await rig.ExecuteAsync(Cancel(Guid.NewGuid()));
        var second = await rig.CompensateAsync(message);

        Assert.True(first.Success);
        Assert.Equal(first, second);
        Assert.Equal(OrderStatus.Cancelled, rig.Current!.Status);
        var logged = Single(rig.Logs, "order_mutation.replayed", LogLevel.Information);
        Assert.Contains(logged.State, p => p.Key == "Operation" && Equals(p.Value, "reverse"));
    }

    [Fact]
    public async Task Row1_ARepeatedReversal_ReplaysARefusalToo()
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        await rig.ExecuteAsync(Cancel(reference));
        var message = new CompensateOrderMutation(reference, "ORD-0003", "Shipped");

        var first = await rig.CompensateAsync(message);
        var second = await rig.CompensateAsync(message);

        Assert.False(first.Success);
        Assert.Equal(first, second);
        Single(rig.Logs, "order_mutation.compensation_mismatch", LogLevel.Error);
        Single(rig.Logs, "order_mutation.replayed", LogLevel.Information);
    }

    [Theory]
    [InlineData("ORD-0004", "Processing")] // another order
    [InlineData("ORD-0003", "Shipped")]    // another status
    public async Task Row2_AReversalWithAnotherRequestForAReferenceAlreadyReversed_IsAKeyConflict(string orderId, string revertTo)
    {
        var rig = await StartAsync();
        var reference = Guid.NewGuid();
        var executed = await rig.ExecuteAsync(Cancel(reference));
        await rig.CompensateAsync(new CompensateOrderMutation(reference, "ORD-0003", executed.PriorStatus));
        rig.Overlay.Set("ORD-0003", OrderStatus.Cancelled); // a conflict must not touch this

        var conflict = await rig.CompensateAsync(new CompensateOrderMutation(reference, orderId, revertTo));

        Assert.False(conflict.Success);
        Assert.Equal(ConflictText, conflict.FailureReason);
        Assert.Equal(new OrderMutationOverride(OrderStatus.Cancelled, null), rig.Current);
        var logged = Single(rig.Logs, "order_mutation.key_conflict", LogLevel.Error);
        Assert.Contains(logged.State, p => p.Key == "Operation" && Equals(p.Value, "reverse"));
    }

    // ---- A reply that throws -------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReplyThatThrows_DoesNotFault_LogsReplyFailedWithTheReverseOperation_AndTheReversalStays(bool faultedTask)
    {
        var overlay = new OrderMutationOverlay();
        var logs = new CapturingLoggerProvider();
        var reference = Guid.NewGuid();
        var seed = OrderStore.GetOrders(FixedTimeProvider.DefaultToday).First(o => o.OrderId == "ORD-0003");
        overlay.Execute(Cancel(reference), seed);
        var consumer = new CompensateOrderMutationConsumer(overlay, new LoggerOf<CompensateOrderMutationConsumer>(logs.CreateLogger("test")));
        var message = new CompensateOrderMutation(reference, "ORD-0003", "Processing");
        var (context, handle) = ThrowingContext<CompensateOrderMutation>.Build(message, faultedTask);

        await consumer.Consume(context); // completes without throwing

        Assert.Equal(1, handle.Replies);
        var failed = Single(logs, "order_mutation.reply_failed", LogLevel.Warning);
        Assert.IsType<InvalidOperationException>(failed.Exception);
        Assert.Contains(failed.State, p => p.Key == "Operation" && Equals(p.Value, "reverse"));
        Assert.Contains(failed.State, p => p.Key == "Reference" && Equals(p.Value, reference));

        // The reversal stays decided: the order is restored, and a repeat replays the answer.
        Assert.False(overlay.TryGet("ORD-0003", out _));
        var repeat = overlay.Compensate(message);
        Assert.Equal(LegDisposition.Replayed, repeat.Disposition);
        Assert.True(repeat.Answer.Success);
    }
}
