namespace NexusOps.Contracts.Dtos;

/// <summary>The orders in one status, or all orders (feature 037, FR-004).</summary>
/// <param name="Orders">Sorted by order ID, and limited in number.</param>
/// <param name="TotalCount">How many orders match, also those beyond the limit.</param>
public sealed record OrderListing(OrderListItem[] Orders, int TotalCount);

/// <summary>One listed order (feature 037, FR-003).</summary>
/// <param name="Status">The current status, one of <see cref="OrderStatusNames.All"/>.</param>
/// <param name="RefundedAmount">The refunded amount; null if nothing was refunded.</param>
public sealed record OrderListItem(
    string OrderId,
    string Status,
    decimal TotalAmount,
    decimal? RefundedAmount,
    DateOnly ExpectedDelivery);
