using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.OrderService.Data;
using NexusOps.OrderService.Models;

namespace NexusOps.Tests.Orders;

/// <summary>
/// Feature 030 FR-004, SC-005: one lock covers the whole of a step, so two changes to one order are
/// serialised and the second is checked against the first's result, and two deliveries of one leg
/// apply it once. Each run uses a fresh overlay and releases two threads together with a
/// <see cref="Barrier"/>.
/// </summary>
public sealed class OrderMutationConcurrencyTests
{
    private const int Runs = 200;

    private static readonly Order Seed = OrderStore.GetOrders(FixedTimeProvider.DefaultToday).First(o => o.OrderId == "ORD-0003");

    private static (T First, T Second) Race<T>(Func<T> first, Func<T> second)
    {
        using var barrier = new Barrier(2);
        var a = Task.Factory.StartNew(() => { barrier.SignalAndWait(); return first(); }, TaskCreationOptions.LongRunning);
        var b = Task.Factory.StartNew(() => { barrier.SignalAndWait(); return second(); }, TaskCreationOptions.LongRunning);
        return (a.GetAwaiter().GetResult(), b.GetAwaiter().GetResult());
    }

    [Fact]
    public void ARefundAndACancellationOfOneOrder_NeverBothApply()
    {
        for (var run = 0; run < Runs; run++)
        {
            var overlay = new OrderMutationOverlay();
            var refund = new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Refund, "ORD-0003", 10m);
            var cancel = new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Cancellation, "ORD-0003", null);

            var (refundDecision, cancelDecision) = Race(() => overlay.Execute(refund, Seed), () => overlay.Execute(cancel, Seed));

            Assert.True(refundDecision.Answer.Success ^ cancelDecision.Answer.Success, $"run {run}: exactly one must succeed");
            Assert.True(overlay.TryGet("ORD-0003", out var @override));

            if (refundDecision.Answer.Success)
            {
                Assert.Equal(new OrderMutationOverride(OrderStatus.Refunded, 10m), @override);
                Assert.Equal("Cannot cancel a refunded order.", cancelDecision.Answer.FailureReason);
                Assert.Equal(LegDisposition.Refused, cancelDecision.Disposition);
            }
            else
            {
                Assert.Equal(new OrderMutationOverride(OrderStatus.Cancelled, null), @override);
                Assert.Equal("Cannot refund a cancelled order.", refundDecision.Answer.FailureReason);
                Assert.Equal(LegDisposition.Refused, refundDecision.Disposition);
            }
        }
    }

    [Fact]
    public void OneLegDeliveredTwiceAtOnce_AppliesOnce_BothAnswersEqual_ExactlyOneReplayed()
    {
        for (var run = 0; run < Runs; run++)
        {
            var overlay = new OrderMutationOverlay();
            var message = new ExecuteOrderMutation(Guid.NewGuid(), OrderActionType.Refund, "ORD-0003", 10m);

            var (one, two) = Race(() => overlay.Execute(message, Seed), () => overlay.Execute(message, Seed));

            Assert.True(one.Answer.Success, $"run {run}");
            Assert.True(two.Answer.Success, $"run {run}");
            Assert.Equal(one.Answer.PriorStatus, two.Answer.PriorStatus);
            Assert.Equal(one.Answer.FailureReason, two.Answer.FailureReason);
            Assert.Equal(one.Answer.LineItems, two.Answer.LineItems);
            Assert.Equal(1, new[] { one, two }.Count(d => d.Disposition == LegDisposition.Replayed));
            Assert.Equal(1, new[] { one, two }.Count(d => d.Disposition == LegDisposition.Applied));
            Assert.True(overlay.TryGet("ORD-0003", out var @override));
            Assert.Equal(new OrderMutationOverride(OrderStatus.Refunded, 10m), @override);
        }
    }
}
