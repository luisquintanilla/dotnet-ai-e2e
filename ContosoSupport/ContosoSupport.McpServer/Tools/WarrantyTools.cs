using System.ComponentModel;
using ModelContextProtocol.Server;

namespace ContosoSupport.McpServer.Tools;

[McpServerToolType]
public class WarrantyTools
{
    [McpServerTool, Description("Check if a product's warranty is still active for a given order")]
    public static object CheckWarranty(
        [Description("The order ID to check warranty for")] string orderId)
    {
        var order = MockData.Orders.FirstOrDefault(o => o.OrderId == orderId);
        if (order is null) return new { error = $"Order {orderId} not found" };

        var customer = MockData.Customers.FirstOrDefault(c => c.Email == order.Email);
        var baseDays = MockData.WarrantyDays.GetValueOrDefault(order.ProductId, 90);
        var bonusDays = customer?.IsPremium == true ? MockData.PremiumExtensionDays : 0;
        var totalDays = baseDays + bonusDays;
        var expiryDate = order.PurchaseDate.AddDays(totalDays);
        var isActive = DateOnly.FromDateTime(DateTime.Today) <= expiryDate;

        return new { order.OrderId, order.ProductName, order.ProductId,
            PurchaseDate = order.PurchaseDate.ToString("yyyy-MM-dd"),
            WarrantyDays = totalDays, PremiumBonus = bonusDays > 0,
            ExpiryDate = expiryDate.ToString("yyyy-MM-dd"),
            IsActive = isActive,
            Status = isActive ? "WARRANTY ACTIVE" : "WARRANTY EXPIRED" };
    }

    [McpServerTool, Description("Initiate a warranty replacement for an order")]
    public static object InitiateReplacement(
        [Description("The order ID to replace")] string orderId)
    {
        var order = MockData.Orders.FirstOrDefault(o => o.OrderId == orderId);
        if (order is null) return new { error = $"Order {orderId} not found" };

        var trackingNumber = $"TRK-2026-{Random.Shared.Next(10000, 99999)}";
        return new { order.OrderId, order.ProductName,
            ReplacementStatus = "APPROVED",
            TrackingNumber = trackingNumber,
            EstimatedDelivery = "3-5 business days",
            Instructions = "Please return the defective unit using the prepaid shipping label sent to your email." };
    }
}
