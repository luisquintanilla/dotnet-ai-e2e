using System.ComponentModel;
using ModelContextProtocol.Server;

namespace ContosoSupport.McpServer.Tools;

[McpServerToolType]
public class OrderTools
{
    [McpServerTool, Description("Look up order details by order ID")]
    public static object? LookupOrder(
        [Description("The order ID, e.g. ORD-2025-1001")] string orderId)
    {
        var order = MockData.Orders.FirstOrDefault(o => o.OrderId == orderId);
        return order is null
            ? new { error = $"Order {orderId} not found" }
            : new { order.OrderId, order.Email, order.ProductName, order.ProductId,
                    PurchaseDate = order.PurchaseDate.ToString("yyyy-MM-dd"),
                    order.Status, Price = order.Price.ToString("C") };
    }

    [McpServerTool, Description("Get all orders for a customer by email address")]
    public static object GetCustomerOrders(
        [Description("Customer email address")] string email)
    {
        var orders = MockData.Orders.Where(o => o.Email == email).ToArray();
        return new { customerEmail = email, orderCount = orders.Length,
            orders = orders.Select(o => new { o.OrderId, o.ProductName,
                PurchaseDate = o.PurchaseDate.ToString("yyyy-MM-dd"), o.Status }) };
    }
}
