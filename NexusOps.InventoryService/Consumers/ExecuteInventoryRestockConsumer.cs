using MassTransit;
using NexusOps.Contracts.Messages;
using NexusOps.InventoryService.Data;

namespace NexusOps.InventoryService.Consumers;

/// <summary>
/// Restocks the inventory reserved by a cancelled order's line items — cancellation's second
/// dependency, and the one whose failure this feature's compensation story is built around
/// (spec.md User Story 4). An unrecognized SKU still records a delta (no lookup against
/// <see cref="InventoryStore"/> happens here) — harmless in practice, since
/// <c>InventoryMutationOverlayExtensions.ApplyOverlay</c> only ever reads a delta for a SKU that
/// already exists in <see cref="InventoryStore.Records"/>.
/// <para>
/// A repeat is recognised by the action's reference (feature 030): the overlay's ledger answers a
/// repeat of the same request from the record, and refuses a different request that reuses the
/// reference. The answer is sent after the ledger's lock is released. If sending it fails, the
/// failure is logged and not rethrown: the message is acknowledged, no fault is sent, and the restock
/// stays recorded, so a fault always means that nothing was applied.
/// </para>
/// </summary>
public sealed class ExecuteInventoryRestockConsumer(InventoryMutationOverlay overlay, ILogger<ExecuteInventoryRestockConsumer> logger)
    : IConsumer<ExecuteInventoryRestock>
{
    public async Task Consume(ConsumeContext<ExecuteInventoryRestock> context)
    {
        var decision = overlay.Restock(context.Message);

        switch (decision.Disposition)
        {
            case InventoryRestockDisposition.Replayed:
                InventoryRestockLog.Replayed(logger, context.Message.CorrelationId);
                break;
            case InventoryRestockDisposition.KeyConflict:
                InventoryRestockLog.KeyConflict(logger, context.Message.CorrelationId);
                break;
        }

        try
        {
            await context.RespondAsync(decision.Answer);
        }
        catch (Exception exception)
        {
            InventoryRestockLog.ReplyFailed(logger, context.Message.CorrelationId, exception);
        }
    }
}
