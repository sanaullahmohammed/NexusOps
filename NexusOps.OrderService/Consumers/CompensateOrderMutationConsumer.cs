using MassTransit;
using NexusOps.Contracts.Messages;
using NexusOps.OrderService.Data;

namespace NexusOps.OrderService.Consumers;

/// <summary>
/// Reverses the change an earlier <see cref="ExecuteOrderMutation"/> made, when a later, required
/// dependency (inventory restock) failed to complete (spec.md FR-011, User Story 4). Since
/// feature 030 it no longer sets whatever status it is told: <see cref="OrderMutationOverlay.Compensate"/>
/// reverses only the change recorded for the action's reference, restores exactly what that change
/// replaced, and refuses anything else with a reason (contracts/leg-idempotency.md, reversal rows
/// 1–8). The answer is sent after the lock is released, and a reply that cannot be sent is logged,
/// never faulted.
/// </summary>
public sealed class CompensateOrderMutationConsumer(
    OrderMutationOverlay overlay,
    ILogger<CompensateOrderMutationConsumer> logger) : IConsumer<CompensateOrderMutation>
{
    public async Task Consume(ConsumeContext<CompensateOrderMutation> context)
    {
        var message = context.Message;
        var decision = overlay.Compensate(message);

        switch (decision.Disposition)
        {
            case LegDisposition.Replayed:
                OrderMutationLog.Replayed(logger, message.CorrelationId, OrderMutationLog.Reverse);
                break;
            case LegDisposition.KeyConflict:
                OrderMutationLog.KeyConflict(logger, message.CorrelationId, OrderMutationLog.Reverse);
                break;
            case LegDisposition.Refused:
                OrderMutationLog.CompensationRefused(logger, message.CorrelationId, decision.RefusalCode!);
                break;
            case LegDisposition.Mismatch:
                OrderMutationLog.CompensationMismatch(logger, message.CorrelationId);
                break;
        }

        try
        {
            await context.RespondAsync(decision.Answer);
        }
        catch (Exception exception)
        {
            OrderMutationLog.ReplyFailed(logger, exception, message.CorrelationId, OrderMutationLog.Reverse);
        }
    }
}
