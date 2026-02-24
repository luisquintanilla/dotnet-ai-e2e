namespace ContosoSupport.McpServer;

public static class MockData
{
    public record Customer(string Email, string Name, bool IsPremium);
    public record Order(string OrderId, string Email, string ProductName, string ProductId,
        DateOnly PurchaseDate, string Status, decimal Price);

    public static readonly Customer[] Customers =
    [
        new("jane@example.com", "Jane Doe", true),
        new("john@example.com", "John Smith", false),
        new("sarah@example.com", "Sarah Johnson", false),
        new("mike@example.com", "Mike Wilson", true),
    ];

    public static readonly Order[] Orders =
    [
        new("ORD-2025-1001", "jane@example.com", "Contoso X500 Headphones", "X500",
            new DateOnly(2025, 12, 15), "Delivered", 199.99m),
        new("ORD-2025-1002", "jane@example.com", "Contoso W300 Watch", "W300",
            new DateOnly(2025, 11, 20), "Delivered", 249.99m),
        new("ORD-2026-1003", "john@example.com", "Contoso S200 Speaker", "S200",
            new DateOnly(2026, 1, 10), "Delivered", 149.99m),
        new("ORD-2026-1004", "sarah@example.com", "Contoso T100 Earbuds", "T100",
            new DateOnly(2026, 2, 1), "Shipped", 29.99m),
        new("ORD-2026-1005", "mike@example.com", "Contoso H800 Home Hub", "H800",
            new DateOnly(2025, 6, 15), "Delivered", 299.99m),
        new("ORD-2026-1006", "mike@example.com", "Contoso X500 Headphones", "X500",
            new DateOnly(2026, 1, 28), "Delivered", 199.99m),
    ];

    public static readonly Dictionary<string, int> WarrantyDays = new()
    {
        ["X500"] = 90,
        ["S200"] = 365,
        ["T100"] = 30,
        ["H800"] = 730,
        ["W300"] = 365,
    };

    public static int PremiumExtensionDays => 90;
}
