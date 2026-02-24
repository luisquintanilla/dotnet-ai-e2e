var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithTools<ContosoSupport.McpServer.Tools.OrderTools>()
    .WithTools<ContosoSupport.McpServer.Tools.WarrantyTools>();

var app = builder.Build();
app.MapDefaultEndpoints();
app.MapMcp();
app.Run();
