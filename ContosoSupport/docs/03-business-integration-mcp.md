# Layer 3: Model Context Protocol — Business Integration

> The MCP server exposes order lookup, customer queries, warranty checking, and replacement initiation as discoverable tools that any MCP-compatible AI client can invoke.

## The Problem

The Research agent can answer questions about products by searching documentation. But customers
don't just ask about products — they ask about *their* orders:

- "Where's my order ORD-2025-1001?"
- "Is my warranty still active?"
- "I want a replacement for my broken headphones."

These require the AI to **take actions** — query a database, perform date calculations, create
replacement records. You can't answer these from documentation alone. The AI needs access to
business systems.

The naive approach is to write custom REST endpoints and teach each agent how to call them. But
this creates tight coupling: every agent needs to know the URL, the request/response format, and
the authentication scheme for every tool. Add a new tool and you update every agent.

## How MCP Solves It

The **Model Context Protocol (MCP)** is an open standard that defines how AI models discover and
invoke tools. Instead of custom integrations, you expose tools through a protocol that any
MCP-compatible client understands:

```
  Traditional Approach                   MCP Approach
  ────────────────────                   ────────────────

  Agent A ──▶ Custom REST ──▶ Orders     Agent A ──┐
  Agent B ──▶ Custom REST ──▶ Orders     Agent B ──┼──▶ MCP Server ──▶ Tools
  Agent C ──▶ Custom gRPC ──▶ Warranty   Agent C ──┘    (auto-discovery)
                                          ▲
  (N agents × M tools = N×M              Any MCP client works
   integration points)                    (N agents × 1 protocol)
```

Why MCP over custom REST:
- **Tool discovery** — Clients query the server for available tools and their schemas at runtime
- **Standardized schemas** — Parameter types, descriptions, and return types follow a spec
- **Ecosystem compatibility** — Any MCP client (Claude, GPT, custom agents) can use your tools
- **Transport flexibility** — HTTP, SSE, or stdio — same tool code, different transports

## Our MCP Server

The Contoso MCP server exposes four tools across two tool classes:

```
┌──────────────────────────────────────────────────────────┐
│                    MCP Server                            │
│                                                          │
│  ┌─────────────────────┐   ┌──────────────────────────┐  │
│  │    OrderTools        │   │    WarrantyTools          │  │
│  │                      │   │                           │  │
│  │  • lookup_order      │   │  • check_warranty         │  │
│  │  • get_customer_     │   │  • initiate_replacement   │  │
│  │    orders            │   │                           │  │
│  └─────────────────────┘   └──────────────────────────┘  │
│                                                          │
│  Transport: HTTP (MapMcp)                                │
│  Discovery: Automatic via [McpServerTool] attributes     │
└──────────────────────────────────────────────────────────┘
```

### Server Setup

The MCP server is a minimal ASP.NET Core app — just 10 lines:

```csharp
// From McpServer/Program.cs
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddMcpServer()
    .WithTools<ContosoSupport.McpServer.Tools.OrderTools>()
    .WithTools<ContosoSupport.McpServer.Tools.WarrantyTools>();

var app = builder.Build();
app.MapDefaultEndpoints();
app.MapMcp();
app.Run();
```

`AddMcpServer()` registers the MCP protocol handler. `.WithTools<T>()` scans the type for methods
marked with `[McpServerTool]` and registers them as discoverable tools. `MapMcp()` maps the MCP
HTTP transport endpoints.

### Order Tools

```csharp
// From McpServer/Tools/OrderTools.cs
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
            : new { order.OrderId, order.Email, order.ProductName,
                    order.ProductId,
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
                PurchaseDate = o.PurchaseDate.ToString("yyyy-MM-dd"),
                o.Status }) };
    }
}
```

The `[McpServerToolType]` attribute marks the class as containing MCP tools. Each `[McpServerTool]`
method becomes a discoverable tool. The `[Description]` attributes on parameters become the tool
schema — they tell the AI what each parameter means and how to format values.

### Warranty Tools with Business Logic

The warranty tools are more interesting because they encode real business rules:

```csharp
// From McpServer/Tools/WarrantyTools.cs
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
```

The warranty calculation demonstrates a multi-step business rule:
1. Look up the order by ID
2. Find the customer record to check premium status
3. Get the base warranty period for the product (30–730 days depending on product)
4. Add 90 bonus days if the customer is a premium member
5. Calculate expiry date and compare to today
6. Return a structured result with all the details

The AI never implements this logic itself — it calls the tool and gets a definitive answer.

### Mock Data Design

The mock data is designed to create interesting test scenarios:

```csharp
// From McpServer/MockData.cs
public static readonly Dictionary<string, int> WarrantyDays = new()
{
    ["X500"] = 90,    // Headphones — short warranty
    ["S200"] = 365,   // Speaker — 1 year
    ["T100"] = 30,    // Earbuds — very short (budget product)
    ["H800"] = 730,   // Home Hub — 2 years (premium product)
    ["W300"] = 365,   // Watch — 1 year
};

public static int PremiumExtensionDays => 90;
```

Combined with purchase dates that use realistic recent dates, this creates scenarios where some
warranties are active and others have expired — depending on when you run the demo. Premium
customers (Jane, Mike) get 90 extra days, creating edge cases where the premium bonus is the
difference between an active and expired warranty.

### Replacement Initiation

The `InitiateReplacement` tool simulates creating a warranty replacement:

```csharp
// From McpServer/Tools/WarrantyTools.cs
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
        Instructions = "Please return the defective unit using the " +
            "prepaid shipping label sent to your email." };
}
```

In production, this would call an order management API. Here it generates a random tracking number
to demonstrate the AI completing an end-to-end workflow: detect frustration → search docs → check
warranty → initiate replacement → provide tracking number.

## HTTP Transport + Aspire Service Discovery

The MCP server uses HTTP transport and is registered with Aspire:

```csharp
// From AppHost/AppHost.cs
var mcpServer = builder.AddProject<Projects.ContosoSupport_McpServer>("mcp-server");

var agentWorker = builder.AddProject<Projects.ContosoSupport_AgentWorker>("agent-worker")
    .WithReference(mcpServer)
    // ...
```

The `.WithReference(mcpServer)` tells Aspire to make the MCP server discoverable to the
AgentWorker via service discovery. The AgentWorker's Response agent connects to the MCP server
at runtime to discover and invoke tools — no hardcoded URLs.

## Key Concepts

- **`[McpServerTool]` + `[Description]` is all you need** — Tool schema is derived from attributes; no separate schema files to maintain
- **Business logic stays in the tool** — The AI calls the tool and trusts the result; it doesn't re-implement warranty math
- **Mock data creates realistic edge cases** — Premium vs. standard customers, varying warranty periods, and recent dates produce interesting scenarios
- **MCP is transport-agnostic** — The same tool classes work over HTTP, SSE, or stdio; only `MapMcp()` changes
- **Aspire service discovery** — The AgentWorker finds the MCP server by name, not URL
- **Separation of concerns** — The MCP server knows nothing about agents or workflows; it just exposes tools
