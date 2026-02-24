using ContosoSupport.AgentWorker.Agents;
using ContosoSupport.Shared;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Microsoft.SemanticKernel.Connectors.SqliteVec;
using ModelContextProtocol.Client;
using System.ComponentModel;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddOpenAIResponses();

// Azure OpenAI via Aspire integration
var openai = builder.AddAzureOpenAIClient("openai");
openai.AddChatClient("gpt-4.1")
    .UseFunctionInvocation()
    .UseOpenTelemetry(configure: c =>
        c.EnableSensitiveData = builder.Environment.IsDevelopment());
openai.AddEmbeddingGenerator("text-embedding-3-small");

// SQLite vector store (same DB as Ingestion)
var vectorDbPath = builder.Configuration["VECTOR_DB_PATH"]
    ?? Path.Combine(AppContext.BaseDirectory, "vectorstore.db");
var connectionString = $"Data Source={vectorDbPath}";
builder.Services.AddSqliteVectorStore(_ => connectionString);
builder.Services.AddSqliteCollection<string, IngestedChunk>(
    IngestedChunk.CollectionName, connectionString);

// HTTP client for Python sentiment service (via Aspire service discovery)
builder.Services.AddHttpClient("sentiment-agent", client =>
{
    client.BaseAddress = new Uri("https+http://sentiment-agent");
});

// --- Research Agent with vector search tool ---
builder.Services.AddAIAgent(
    "research",
    instructions: "Search Contoso product documentation to find info relevant to the customer's question. " +
                  "Focus on product specs, troubleshooting, and policy details. " +
                  "Always call the search tool before answering.",
    description: "Searches Contoso product documentation",
    chatClientServiceKey: null)
    .WithAITool(sp =>
    {
        var vectorCollection = sp.GetRequiredService<VectorStoreCollection<string, IngestedChunk>>();

        [Description("Searches Contoso product documentation for relevant information")]
        async Task<IEnumerable<string>> SearchDocuments(
            [Description("The search query phrase")] string query)
        {
            var results = vectorCollection.SearchAsync(query, top: 3);
            return await results
                .Select(r => $"[{r.Record.DocumentId}]: {r.Record.Text}")
                .ToListAsync();
        }

        return AIFunctionFactory.Create(SearchDocuments, name: "search_documents");
    });

// --- Sentiment Proxy Agent (custom AIAgent) ---
builder.Services.AddAIAgent("sentiment", (sp, key) =>
{
    var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
    var httpClient = httpClientFactory.CreateClient("sentiment-agent");
    return new SentimentProxyAgent(httpClient);
});

// --- Response Agent (MCP tools added after build) ---
builder.Services.AddAIAgent(
    "response",
    instructions: """
        You are the customer-facing Contoso Electronics support agent.
        Use context from previous agents (research results and sentiment analysis).
        If sentiment is NEGATIVE, be empathetic, acknowledge frustration, and prioritize speed.
        Take action using your tools to look up orders, check warranties, and initiate replacements.
        Always be helpful, professional, and action-oriented.
        """,
    description: "Customer-facing support agent with order/warranty tools",
    chatClientServiceKey: null);

// --- Workflow: Research || Sentiment → Response ---
var supportWorkflow = builder.AddWorkflow("support-workflow", (sp, key) =>
{
    var research = sp.GetRequiredKeyedService<AIAgent>("research");
    var sentiment = sp.GetRequiredKeyedService<AIAgent>("sentiment");
    var response = sp.GetRequiredKeyedService<AIAgent>("response");

    var concurrentStep = AgentWorkflowBuilder.BuildConcurrent(
        "research-and-sentiment", [research, sentiment]);

    var concurrentAgent = concurrentStep.AsAIAgent(name: "research-and-sentiment");
    return AgentWorkflowBuilder.BuildSequential(key, [concurrentAgent, response]);
}).AddAsAIAgent();

var app = builder.Build();
app.MapDefaultEndpoints();
app.UseDeveloperExceptionPage();

// Expose workflow as OpenAI Chat Completions API
app.MapOpenAIChatCompletions(supportWorkflow, path: "/v1/chat/completions");

app.Run();
