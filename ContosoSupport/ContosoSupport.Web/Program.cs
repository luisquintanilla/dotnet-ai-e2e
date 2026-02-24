using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;
using System.ClientModel;
using System.ClientModel.Primitives;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

// HTTP client for AgentWorker via Aspire service discovery
builder.Services.AddHttpClient("agent-worker", client =>
{
    client.BaseAddress = new Uri("https+http://agent-worker");
});

// OpenAI Chat client pointing at AgentWorker's /v1/chat/completions endpoint
builder.Services.AddChatClient(sp =>
{
    var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
    var httpClient = httpClientFactory.CreateClient("agent-worker");
    var options = new OpenAIClientOptions
    {
        Endpoint = new Uri(httpClient.BaseAddress!, "/v1/"),
        Transport = new HttpClientPipelineTransport(httpClient)
    };
    return new ChatClient(
        model: "support-workflow",
        credential: new ApiKeyCredential("not-needed"),
        options: options).AsIChatClient();
});

var app = builder.Build();
app.MapDefaultEndpoints();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseHttpsRedirection();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<ContosoSupport.Web.Components.App>().AddInteractiveServerRenderMode();
app.Run();
