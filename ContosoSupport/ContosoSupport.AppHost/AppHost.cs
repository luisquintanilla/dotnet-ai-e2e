var builder = DistributedApplication.CreateBuilder(args);

// Azure OpenAI
// - Publish mode: provisions via Bicep (Azure deployment)
// - Run mode: reads connection string from user-secrets / config
//
// For local dev, set the connection string in user-secrets:
//   cd ContosoSupport.AppHost
//   dotnet user-secrets set "ConnectionStrings:openai" "Endpoint=https://{your-account}.openai.azure.com/;Key={your-key}"
//
// Or use DefaultAzureCredential (no key needed, just `az login`):
//   dotnet user-secrets set "ConnectionStrings:openai" "https://{your-account}.openai.azure.com/"
//
IResourceBuilder<IResourceWithConnectionString> openai;
if (builder.ExecutionContext.IsPublishMode)
{
    var azure = builder.AddAzureOpenAI("openai");
    azure.AddDeployment(new AzureOpenAIDeployment("gpt-4.1", "gpt-4.1", "2025-04-14"));
    azure.AddDeployment(new AzureOpenAIDeployment("text-embedding-3-small", "text-embedding-3-small", "1"));
    openai = azure;
}
else
{
    openai = builder.AddConnectionString("openai");
}

// Shared vector DB path (used by both Ingestion and AgentWorker)
var vectorDbPath = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "vectorstore.db"));

// Ingestion Worker Service
var ingestion = builder.AddProject<Projects.ContosoSupport_Ingestion>("ingestion")
    .WithReference(openai)
    .WithEnvironment("VECTOR_DB_PATH", vectorDbPath);

// MCP Server
var mcpServer = builder.AddProject<Projects.ContosoSupport_McpServer>("mcp-server");

// Python Sentiment Agent
var pythonSentiment = builder.AddUvicornApp(
    "sentiment-agent", "../PythonSentiment", "src.main:app")
    .WithUv()
    .WithEndpoint("http", endpoint => endpoint.Port = 5200);

// Agent Worker (MAF agents + workflow)
var agentWorker = builder.AddProject<Projects.ContosoSupport_AgentWorker>("agent-worker")
    .WithReference(openai)
    .WithReference(mcpServer)
    .WithReference(pythonSentiment)
    .WithEnvironment("VECTOR_DB_PATH", vectorDbPath)
    .WaitFor(ingestion);

// Blazor Web Frontend
builder.AddProject<Projects.ContosoSupport_Web>("web")
    .WithReference(agentWorker)
    .WaitFor(agentWorker);

builder.Build().Run();
