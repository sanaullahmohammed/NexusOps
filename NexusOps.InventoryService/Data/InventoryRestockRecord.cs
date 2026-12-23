using NexusOps.Contracts.Messages;

namespace NexusOps.InventoryService.Data;

/// <summary>
/// One recorded restock, keyed by the action's reference (feature 030, data-model.md §2). The lines
/// are normalised: SKUs upper-cased, sorted, so two requests with the same lines in any order or case
/// compare equal.
/// </summary>
public sealed record InventoryRestockRecord(
    Guid Reference,
    string OrderId,
    IReadOnlyList<(string Sku, int Quantity)> Lines,
    InventoryRestockExecuted Answer);

/// <summary>What <see cref="InventoryMutationOverlay.Restock"/> did with a delivery.</summary>
public enum InventoryRestockDisposition
{
    /// <summary>First delivery of the reference: the deltas were added and the answer recorded.</summary>
    Applied,

    /// <summary>A repeat of the same request: the stored answer, nothing changed.</summary>
    Replayed,

    /// <summary>A repeat of the reference with a different request: refused, nothing changed or recorded.</summary>
    KeyConflict
}

/// <summary>The answer to send and how it was reached.</summary>
public sealed record InventoryRestockDecision(InventoryRestockExecuted Answer, InventoryRestockDisposition Disposition);
