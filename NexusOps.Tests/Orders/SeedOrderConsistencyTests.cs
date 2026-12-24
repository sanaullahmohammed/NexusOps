using NexusOps.InventoryService.Data;
using NexusOps.OrderService.Data;
using NexusOps.ProductService.Data;

namespace NexusOps.Tests.Orders;

/// <summary>
/// The three services hold their seed data separately, so nothing else notices when they disagree. ORD-0011
/// once named a product and a price that its SKU never had (feature 039, ISSUES.md QUA-14).
/// </summary>
public sealed class SeedOrderConsistencyTests
{
    private static readonly DateOnly Today = new(2026, 6, 1);

    public static TheoryData<string> OrderIds() => new(OrderStore.GetOrders(Today).Select(o => o.OrderId));

    [Theory]
    [MemberData(nameof(OrderIds))]
    public void Every_line_has_the_name_and_price_of_its_product(string orderId)
    {
        var order = OrderStore.GetOrders(Today).Single(o => o.OrderId == orderId);

        Assert.NotEmpty(order.LineItems);
        foreach (var line in order.LineItems)
        {
            var product = ProductStore.Products.SingleOrDefault(p => p.Sku == line.Sku);
            var record = InventoryStore.Records.SingleOrDefault(r => r.Sku == line.Sku);
            Assert.True(product is not null && record is not null, $"{orderId}: {line.Sku} has no product or no inventory record");
            Assert.True(
                (line.ProductName, line.UnitPrice) == (product.Name, product.UnitPrice),
                $"{orderId}: {line.Sku} is '{line.ProductName}' at {line.UnitPrice}, but the product is '{product.Name}' at {product.UnitPrice}");
            Assert.True(line.ProductName == record.ProductName, $"{orderId}: {line.Sku} is '{line.ProductName}', but the inventory says '{record.ProductName}'");
        }
    }

    [Theory]
    [MemberData(nameof(OrderIds))]
    public void Every_total_is_the_sum_of_its_lines(string orderId)
    {
        var order = OrderStore.GetOrders(Today).Single(o => o.OrderId == orderId);
        var sum = order.LineItems.Sum(l => l.Quantity * l.UnitPrice);

        Assert.True(order.TotalAmount == sum, $"{orderId}: the total is {order.TotalAmount}, but its lines add up to {sum}");
    }
}
