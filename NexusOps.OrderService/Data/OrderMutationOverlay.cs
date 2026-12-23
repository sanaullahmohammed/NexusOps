using System.Collections.Concurrent;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.OrderService.Models;

namespace NexusOps.OrderService.Data;

/// <summary>One order's recorded override: the status an approval-gated action set, and, for a refund, the amount actually applied.</summary>
public sealed record OrderMutationOverride(OrderStatus Status, decimal? RefundedAmount);

/// <summary>How a leg's delivery was decided (feature 030, contracts/leg-idempotency.md).</summary>
public enum LegDisposition
{
    /// <summary>First delivery, and the change (or the reversal) was made.</summary>
    Applied,

    /// <summary>First delivery, and the request was refused on its merits. The refusal is recorded.</summary>
    Refused,

    /// <summary>A repeat of a decided request: the stored answer, with nothing changed.</summary>
    Replayed,

    /// <summary>A known reference with a different request: refused, with nothing recorded or changed.</summary>
    KeyConflict,

    /// <summary>A reversal whose status is not the one the change replaced (reversal row 6).</summary>
    Mismatch
}

/// <summary>The answer to an <c>ExecuteOrderMutation</c> and how it was decided.</summary>
public sealed record OrderMutationDecision(OrderMutationExecuted Answer, LegDisposition Disposition);

/// <summary>The answer to a <c>CompensateOrderMutation</c>, how it was decided, and, for a refusal, its code.</summary>
public sealed record OrderCompensationDecision(OrderMutationCompensated Answer, LegDisposition Disposition, string? RefusalCode = null);

/// <summary>
/// Process-lifetime-durable mutation state layered on top of <see cref="OrderStore"/>'s otherwise
/// stateless, regenerated-per-call seed data — the minimal-touch way to give this feature's
/// refund/cancellation a real, observable effect without restructuring the proven seed/test
/// surface feature 001/005 already depend on (research.md Decision 7).
/// <para>
/// Since feature 030 it also holds the ledger of every change, one <see cref="OrderMutationRecord"/>
/// per action reference, and one <see cref="Lock"/> covers the ledger and every write to the
/// overrides. So a repeated delivery gets the first answer instead of a false "already refunded",
/// a reversal undoes only the change it names, and two actions on one order are serialised, the
/// second checked against the first's result (research.md D1, D3; FR-001–FR-008). The overrides stay
/// in a <see cref="ConcurrentDictionary{TKey, TValue}"/>, so <see cref="TryGet"/> reads without the
/// lock. Neither the ledger nor the overrides survive a restart, and records are never evicted: an
/// evicted record whose override stayed would bring back the false replay.
/// </para>
/// </summary>
public sealed class OrderMutationOverlay
{
    /// <summary>Said when a reference is delivered again asking for something else.</summary>
    public const string KeyConflictReason = "This reference was already used for a different request.";

    /// <summary>The refusal codes of a reversal, logged as <c>Refusal</c>.</summary>
    public static class RefusalCodes
    {
        public const string UnknownReference = "unknown_reference";
        public const string DifferentOrder = "different_order";
        public const string NothingApplied = "nothing_applied";
        public const string OrderMovedOn = "order_moved_on";
    }

    private readonly ConcurrentDictionary<string, OrderMutationOverride> _overrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, OrderMutationRecord> _ledger = [];
    private readonly Lock _lock = new();

    public bool TryGet(string orderId, out OrderMutationOverride @override) => _overrides.TryGetValue(orderId, out @override!);

    /// <summary>A test seam: sets an order's override, under the lock. No consumer calls it.</summary>
    public void Set(string orderId, OrderStatus status, decimal? refundedAmount = null)
    {
        lock (_lock)
        {
            _overrides[orderId] = new OrderMutationOverride(status, refundedAmount);
        }
    }

    /// <summary>
    /// Decides one delivery of an <c>ExecuteOrderMutation</c>, in the order of
    /// contracts/leg-idempotency.md: a known reference replays or conflicts; a missing seed order is
    /// refused; then eligibility, then the refund amount; then the override is set. Every decided
    /// answer is recorded. The whole step runs under the lock; the caller sends the answer after it.
    /// </summary>
    /// <param name="seedOrder">The order as the seed data has it, or <c>null</c> if there is none.</param>
    public OrderMutationDecision Execute(ExecuteOrderMutation message, Order? seedOrder)
    {
        lock (_lock)
        {
            if (_ledger.TryGetValue(message.CorrelationId, out var known))
            {
                return known.IsSameRequest(message)
                    ? new OrderMutationDecision(known.ExecuteAnswer, LegDisposition.Replayed)
                    : new OrderMutationDecision(
                        new OrderMutationExecuted(message.CorrelationId, false, KeyConflictReason, "unknown", []),
                        LegDisposition.KeyConflict);
            }

            _overrides.TryGetValue(message.OrderId, out var prior);

            if (seedOrder is null)
            {
                return Refuse(message, prior, $"Order {message.OrderId} was not found.", "unknown", []);
            }

            var order = seedOrder.ApplyOverlay(this);
            var priorStatus = order.Status.ToString();
            var lineItems = order.LineItems
                .Select(li => new OrderLineItem(li.Sku, li.ProductName, li.Quantity, li.UnitPrice))
                .ToArray();

            if (!IsEligible(order.Status, message.ActionType, out var failureReason))
            {
                return Refuse(message, prior, failureReason!, priorStatus, lineItems);
            }

            OrderMutationOverride resulting;
            if (message.ActionType == OrderActionType.Refund)
            {
                // Amount is plumbed all the way from the tool call through the saga to this consumer --
                // it must actually be validated and applied here, not just quoted back to the caller
                // (code review finding: a $50 refund on a $500 order was previously executed identically
                // to a full refund, since only Status was ever written).
                var amount = message.Amount;
                if (amount is null or <= 0 || amount > order.TotalAmount)
                {
                    return Refuse(
                        message,
                        prior,
                        $"Refund amount {amount?.ToString() ?? "(none)"} is not valid for an order totaling {order.TotalAmount}.",
                        priorStatus,
                        lineItems);
                }

                resulting = new OrderMutationOverride(OrderStatus.Refunded, amount);
            }
            else
            {
                resulting = new OrderMutationOverride(OrderStatus.Cancelled, null);
            }

            _overrides[seedOrder.OrderId] = resulting;
            var answer = new OrderMutationExecuted(message.CorrelationId, true, null, priorStatus, lineItems);
            _ledger[message.CorrelationId] = new OrderMutationRecord(
                message.CorrelationId, message.OrderId, message.ActionType, message.Amount, true, prior, resulting, answer);
            return new OrderMutationDecision(answer, LegDisposition.Applied);
        }
    }

    /// <summary>
    /// Decides one delivery of a <c>CompensateOrderMutation</c> by the first row of the reversal table
    /// in contracts/leg-idempotency.md that applies, under the same lock as <see cref="Execute"/>. It
    /// compares <c>RevertToStatus</c> with the recorded prior status name as a string, ignoring case,
    /// and never parses it. Rows 4–8 store the request and the answer on the record, so a repeated
    /// reversal gets the first result; row 3 has no record to store on, so a repeat decides again.
    /// </summary>
    public OrderCompensationDecision Compensate(CompensateOrderMutation message)
    {
        lock (_lock)
        {
            // Rows 1 and 2: a reversal was already decided for this reference.
            if (_ledger.TryGetValue(message.CorrelationId, out var record) && record.ReversalRequest is { } decided)
            {
                return string.Equals(decided.OrderId, message.OrderId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(decided.RevertToStatus, message.RevertToStatus, StringComparison.OrdinalIgnoreCase)
                    ? new OrderCompensationDecision(record.ReversalAnswer!, LegDisposition.Replayed)
                    : new OrderCompensationDecision(
                        new OrderMutationCompensated(message.CorrelationId, false, KeyConflictReason),
                        LegDisposition.KeyConflict);
            }

            // Row 3: no record.
            if (record is null)
            {
                return new OrderCompensationDecision(
                    new OrderMutationCompensated(message.CorrelationId, false, "No change is recorded for this reference."),
                    LegDisposition.Refused,
                    RefusalCodes.UnknownReference);
            }

            // Row 4: the record is of another order.
            if (!string.Equals(record.OrderId, message.OrderId, StringComparison.OrdinalIgnoreCase))
            {
                return Decide(record, message, false, "This reference changed a different order.", LegDisposition.Refused, RefusalCodes.DifferentOrder);
            }

            // Row 5: the record is a refusal, so nothing was applied.
            if (!record.Applied)
            {
                return Decide(record, message, false, "Nothing was applied for this reference.", LegDisposition.Refused, RefusalCodes.NothingApplied);
            }

            // Row 6: the status is not the one the change replaced.
            if (!string.Equals(record.ExecuteAnswer.PriorStatus, message.RevertToStatus, StringComparison.OrdinalIgnoreCase))
            {
                return Decide(
                    record, message, false, "The requested status does not match the status before this change.", LegDisposition.Mismatch);
            }

            // Row 7: the order has been changed since.
            _overrides.TryGetValue(record.OrderId, out var current);
            if (current != record.ResultingOverride)
            {
                return Decide(
                    record, message, false, "The order has changed since this action; it was not reverted.",
                    LegDisposition.Refused, RefusalCodes.OrderMovedOn);
            }

            // Row 8: restore the prior override exactly, or remove the entry if there was none.
            if (record.PriorOverride is { } prior)
            {
                _overrides[record.OrderId] = prior;
            }
            else
            {
                _overrides.TryRemove(record.OrderId, out _);
            }

            return Decide(record, message, true, null, LegDisposition.Applied);
        }
    }

    private OrderCompensationDecision Decide(
        OrderMutationRecord record, CompensateOrderMutation message, bool success, string? failureReason,
        LegDisposition disposition, string? refusalCode = null)
    {
        var answer = new OrderMutationCompensated(message.CorrelationId, success, failureReason);
        _ledger[record.Reference] = record with
        {
            ReversalRequest = (message.OrderId, message.RevertToStatus),
            ReversalAnswer = answer
        };
        return new OrderCompensationDecision(answer, disposition, refusalCode);
    }

    private OrderMutationDecision Refuse(
        ExecuteOrderMutation message, OrderMutationOverride? prior, string failureReason, string priorStatus, OrderLineItem[] lineItems)
    {
        var answer = new OrderMutationExecuted(message.CorrelationId, false, failureReason, priorStatus, lineItems);
        _ledger[message.CorrelationId] = new OrderMutationRecord(
            message.CorrelationId, message.OrderId, message.ActionType, message.Amount, false, prior, null, answer);
        return new OrderMutationDecision(answer, LegDisposition.Refused);
    }

    private static bool IsEligible(OrderStatus current, OrderActionType actionType, out string? reason)
    {
        switch (actionType)
        {
            case OrderActionType.Refund when current == OrderStatus.Refunded:
                reason = "Order is already refunded.";
                return false;
            case OrderActionType.Refund when current == OrderStatus.Cancelled:
                reason = "Cannot refund a cancelled order.";
                return false;
            case OrderActionType.Cancellation when current == OrderStatus.Cancelled:
                reason = "Order is already cancelled.";
                return false;
            case OrderActionType.Cancellation when current == OrderStatus.Refunded:
                reason = "Cannot cancel a refunded order.";
                return false;
            case OrderActionType.Cancellation when current == OrderStatus.Delivered:
                reason = "Cannot cancel a delivered order.";
                return false;
            default:
                reason = null;
                return true;
        }
    }
}

public static class OrderMutationOverlayExtensions
{
    /// <summary>Returns <paramref name="order"/> with its status (and refunded amount) replaced by any recorded override, or unchanged if none exists.</summary>
    public static Order ApplyOverlay(this Order order, OrderMutationOverlay overlay) =>
        overlay.TryGet(order.OrderId, out var @override) ? order.WithStatus(@override.Status, @override.RefundedAmount) : order;
}
