namespace NexusOps.Contracts;

/// <summary>
/// The order statuses by the names that callers use (feature 037, FR-001). Order-service checks a
/// requested status against <see cref="All"/>, and the agent's tool names them when one is refused.
/// </summary>
public static class OrderStatusNames
{
    public const string Pending = "pending";
    public const string Processing = "processing";
    public const string Shipped = "shipped";
    public const string Delivered = "delivered";
    public const string Delayed = "delayed";
    public const string Cancelled = "cancelled";
    public const string Refunded = "refunded";

    public static IReadOnlyList<string> All { get; } =
        [Pending, Processing, Shipped, Delivered, Delayed, Cancelled, Refunded];
}
