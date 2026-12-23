using MassTransit;
using NexusOps.Contracts.Messages;
using NexusOps.OrderService.Data;

namespace NexusOps.OrderService.Consumers;

/// <summary>
/// Executes an approved refund or cancellation against <see cref="OrderMutationOverlay"/>. One
/// consumer handles both action types — they differ only in target status (research.md Decision
/// 8). Never throws and never silently applies an ineligible mutation (spec.md FR-013): an order
/// already in a status incompatible with the requested action responds <c>Success: false</c> with
/// a reason, leaving the overlay untouched.
/// <para>
/// Since feature 030 the leg is identified by the action's reference. The overlay decides the
/// delivery under one lock (<see cref="OrderMutationOverlay.Execute"/>): a repeat gets the first
/// answer and changes nothing, and a repeat that asks for something else is refused. The answer is
/// sent after the lock is released. A reply that cannot be sent is logged and swallowed, never
/// faulted: the change stays recorded, a repeat replays it, and so a fault always means that
/// nothing was applied (contracts/leg-idempotency.md).
/// </para>
/// </summary>
public sealed class ExecuteOrderMutationConsumer(
    TimeProvider timeProvider,
    OrderMutationOverlay overlay,
    ILogger<ExecuteOrderMutationConsumer> logger) : IConsumer<ExecuteOrderMutation>
{
    public async Task Consume(ConsumeContext<ExecuteOrderMutation> context)
    {
        var message = context.Message;
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var seedOrder = OrderStore.GetOrders(today).FirstOrDefault(o =>
            string.Equals(o.OrderId, message.OrderId, StringComparison.OrdinalIgnoreCase));

        var decision = overlay.Execute(message, seedOrder);

        switch (decision.Disposition)
        {
            case LegDisposition.Replayed:
                OrderMutationLog.Replayed(logger, message.CorrelationId, OrderMutationLog.Execute);
                break;
            case LegDisposition.KeyConflict:
                OrderMutationLog.KeyConflict(logger, message.CorrelationId, OrderMutationLog.Execute);
                break;
        }

        try
        {
            await context.RespondAsync(decision.Answer);
        }
        catch (Exception exception)
        {
            OrderMutationLog.ReplyFailed(logger, exception, message.CorrelationId, OrderMutationLog.Execute);
        }
    }
}
