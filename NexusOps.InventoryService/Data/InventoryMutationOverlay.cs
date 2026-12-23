using System.Collections.Concurrent;
using NexusOps.Contracts.Messages;
using NexusOps.InventoryService.Models;

namespace NexusOps.InventoryService.Data;

/// <summary>
/// Process-lifetime-durable cumulative delta layered on top of <see cref="InventoryStore"/>'s
/// static, immutable seed records — the minimal-touch way to give a cancellation's inventory
/// restock a real, observable effect (research.md Decision 7). Positive only in this feature (a
/// restock always adds stock back); a negative delta is not produced by any consumer this feature
/// adds. A restock has no natural "already restocked" guard (unlike the order change, whose
/// eligibility check refuses a repeat only by accident of its status), so a ledger keyed by the
/// action's reference recognises a repeat and answers it from the record (feature 030, FR-001–FR-003).
/// </summary>
public sealed class InventoryMutationOverlay
{
    /// <summary>The answer a conflicting delivery gets (contracts/leg-idempotency.md).</summary>
    public const string KeyConflictReason = "This reference was already used for a different request.";

    private readonly ConcurrentDictionary<string, int> _deltas = new(StringComparer.OrdinalIgnoreCase);

    // One lock covers the lookup, the deltas and the record (feature 030, research.md D2), so two
    // deliveries of one reference cannot both apply. Reads of a delta stay lock-free.
    private readonly Lock _restockLock = new();
    private readonly Dictionary<Guid, InventoryRestockRecord> _restocks = [];

    public int GetDelta(string sku) => _deltas.TryGetValue(sku, out var delta) ? delta : 0;

    /// <summary>
    /// Decides one <see cref="ExecuteInventoryRestock"/> by its reference. The first delivery adds each
    /// line's delta and records the answer; a repeat of the same request (same order, same lines as a
    /// multiset, SKUs compared case-insensitively) gets the stored answer and changes nothing; a repeat
    /// with a different request is refused and records nothing. The caller sends the answer after this
    /// returns, outside the lock.
    /// </summary>
    public InventoryRestockDecision Restock(ExecuteInventoryRestock message)
    {
        var lines = Normalise(message.Lines);

        lock (_restockLock)
        {
            if (_restocks.TryGetValue(message.CorrelationId, out var existing))
            {
                return existing.OrderId.Equals(message.OrderId, StringComparison.OrdinalIgnoreCase) && existing.Lines.SequenceEqual(lines)
                    ? new InventoryRestockDecision(existing.Answer, InventoryRestockDisposition.Replayed)
                    : new InventoryRestockDecision(
                        new InventoryRestockExecuted(message.CorrelationId, false, KeyConflictReason),
                        InventoryRestockDisposition.KeyConflict);
            }

            foreach (var (sku, quantity) in lines)
            {
                _deltas.AddOrUpdate(sku, quantity, (_, current) => current + quantity);
            }

            var answer = new InventoryRestockExecuted(message.CorrelationId, true, null);
            _restocks[message.CorrelationId] = new InventoryRestockRecord(message.CorrelationId, message.OrderId, lines, answer);
            return new InventoryRestockDecision(answer, InventoryRestockDisposition.Applied);
        }
    }

    // The lines as a sorted list, so equal multisets compare equal; SKUs upper-cased (invariant) to
    // match the case-insensitive delta dictionary.
    private static (string Sku, int Quantity)[] Normalise(InventoryRestockLine[] lines) =>
        [.. lines
            .Select(l => (Sku: l.Sku.ToUpperInvariant(), l.Quantity))
            .OrderBy(l => l.Sku, StringComparer.Ordinal)
            .ThenBy(l => l.Quantity)];
}

public static class InventoryMutationOverlayExtensions
{
    /// <summary>Returns <paramref name="record"/> with <see cref="InventoryRecord.QuantityOnHand"/> adjusted by any recorded delta.</summary>
    public static InventoryRecord ApplyOverlay(this InventoryRecord record, InventoryMutationOverlay overlay)
    {
        var delta = overlay.GetDelta(record.Sku);
        if (delta == 0)
        {
            return record;
        }

        return new InventoryRecord
        {
            Sku = record.Sku,
            ProductName = record.ProductName,
            WarehouseId = record.WarehouseId,
            QuantityOnHand = record.QuantityOnHand + delta,
            ReorderThreshold = record.ReorderThreshold,
            LastUpdated = record.LastUpdated
        };
    }
}
