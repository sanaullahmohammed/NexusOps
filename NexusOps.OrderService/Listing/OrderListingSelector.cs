using NexusOps.Contracts;
using NexusOps.Contracts.Dtos;
using NexusOps.OrderService.Models;

namespace NexusOps.OrderService.Listing;

/// <summary>
/// Selects the orders in one status, or all orders (feature 037, contracts/order-listing.md). Kept
/// separate from the endpoint so that the limit can be tested with more orders than the seed has.
/// </summary>
public static class OrderListingSelector
{
    /// <summary>The most orders one listing holds.</summary>
    public const int MaxOrders = 50;

    /// <summary>
    /// Finds a status by its name, in any case and with spaces around it. Returns <c>false</c> for
    /// anything else, also for a number, which <c>Enum.TryParse</c> alone would accept.
    /// </summary>
    public static bool TryParseStatus(string text, out OrderStatus status)
    {
        var name = text.Trim().ToLowerInvariant();
        status = default;
        return OrderStatusNames.All.Contains(name) && Enum.TryParse(name, ignoreCase: true, out status);
    }

    /// <summary>
    /// Lists <paramref name="orders"/> by order ID. The caller applies approved refunds and
    /// cancellations first, so that an order is found under its current status.
    /// </summary>
    /// <param name="status">The wanted status, or null for all orders.</param>
    public static OrderListing Select(IEnumerable<Order> orders, OrderStatus? status, int limit = MaxOrders)
    {
        var matches = orders
            .Where(o => status is null || o.Status == status)
            .OrderBy(o => o.OrderId, StringComparer.Ordinal)
            .ToArray();

        var items = matches
            .Take(limit)
            .Select(o => new OrderListItem(
                OrderId: o.OrderId,
                Status: o.Status.ToString().ToLowerInvariant(),
                TotalAmount: o.TotalAmount,
                RefundedAmount: o.RefundedAmount,
                ExpectedDelivery: o.ExpectedDelivery))
            .ToArray();

        return new OrderListing(items, matches.Length);
    }
}
