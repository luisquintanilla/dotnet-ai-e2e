# Layer 6: .NET Aspire — Orchestration, Discovery, and Observability

> **Six services, one command: `aspire run` (or `dotnet run --project ContosoSupport.AppHost`) and everything works.**

---

## The Problem: 6 Services, N Connections

The Contoso Support system isn't a single application. It's a distributed system with six services:

```
┌─────────────────────────────────────────────────────────┐
│                    Contoso Support                       │
│                                                         │
│  ┌──────────┐  ┌──────────────┐  ┌──────────────────┐  │
│  │ Blazor   │  │ Agent Worker  │  │ Python Sentiment │  │
│  │ Web UI   │──│ (MAF Agents) │──│ (FastAPI)        │  │
│  └──────────┘  └──────┬───────┘  └──────────────────┘  │
│                       │                                  │
│               ┌───────┴────────┐                        │
│               │                │                        │
│  ┌────────────┴─┐  ┌──────────┴──────┐                 │
│  │ MCP Server   │  │ Ingestion       │                 │
│  │ (Tools)      │  │ (Vector Store)  │                 │
│  └──────────────┘  └─────────────────┘                 │
│                                                         │
│  + Azure OpenAI (external)                              │
└─────────────────────────────────────────────────────────┘
```

Without Aspire, you'd need to:
- Start each service manually, in the right order
- Hardcode or configure every service URL
- Set up OpenTelemetry exporters in each project
- Manage health checks and readiness dependencies
- Hope you remembered to start the ingestion worker before the agent worker

**Aspire solves all of this in 40 lines of code.**

---

## The AppHost: The Entire System in One File

Every Aspire application has an AppHost — the **orchestration manifest** that declares all services,
their dependencies, and how they connect. Here's the complete `AppHost.cs`:

```csharp
var builder = DistributedApplication.CreateBuilder(args);

// Azure OpenAI
// - Publish mode: provisions via Bicep (Azure deployment)
// - Run mode: reads connection string from user-secrets / config
IResourceBuilder<IResourceWithConnectionString> openai;
if (builder.ExecutionContext.IsPublishMode)
{
    var azure = builder.AddAzureOpenAI("openai");
    azure.AddDeployment(new AzureOpenAIDeployment(
        "gpt-4.1", "gpt-4.1", "2025-04-14"));
    azure.AddDeployment(new AzureOpenAIDeployment(
        "text-embedding-3-small", "text-embedding-3-small", "1"));
    openai = azure;
}
else
{
    openai = builder.AddConnectionString("openai");
}

// Shared vector DB path (used by both Ingestion and AgentWorker)
var vectorDbPath = Path.GetFullPath(
    Path.Combine(builder.AppHostDirectory, "..", "vectorstore.db"));

// Ingestion Worker Service
var ingestion = builder.AddProject<Projects.ContosoSupport_Ingestion>(
    "ingestion")
    .WithReference(openai)
    .WithEnvironment("VECTOR_DB_PATH", vectorDbPath);

// MCP Server
var mcpServer = builder.AddProject<Projects.ContosoSupport_McpServer>(
    "mcp-server");

// Python Sentiment Agent
var pythonSentiment = builder.AddUvicornApp(
    "sentiment-agent", "../PythonSentiment", "src.main:app")
    .WithUv()
    .WithEndpoint("http", endpoint => endpoint.Port = 5200);

// Agent Worker (MAF agents + workflow)
var agentWorker = builder.AddProject<Projects.ContosoSupport_AgentWorker>(
    "agent-worker")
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
```

### Line-by-Line Walkthrough

#### Azure OpenAI (Lines 3–25)

```csharp
IResourceBuilder<IResourceWithConnectionString> openai;
if (builder.ExecutionContext.IsPublishMode)
{
    var azure = builder.AddAzureOpenAI("openai");
    azure.AddDeployment(new AzureOpenAIDeployment(
        "gpt-4.1", "gpt-4.1", "2025-04-14"));
    azure.AddDeployment(new AzureOpenAIDeployment(
        "text-embedding-3-small", "text-embedding-3-small", "1"));
    openai = azure;
}
else
{
    openai = builder.AddConnectionString("openai");
}
```

This dual-mode pattern handles two scenarios:
- **`aspire run` / `dotnet run` (local dev):** Uses `AddConnectionString` to read credentials
  from user-secrets. Set up with:
  `dotnet user-secrets set "ConnectionStrings:openai" "https://YOUR-ACCOUNT.openai.azure.com/"`
- **`aspire publish` (Azure deployment):** Uses `AddAzureOpenAI` to provision the resource via Bicep,
  including model deployments and managed identity role assignments.

The string `"openai"` becomes the **connection name** — any service that calls `.WithReference(openai)`
automatically gets the connection string injected. No API keys in code.

#### Shared State

```csharp
var vectorDbPath = Path.GetFullPath(
    Path.Combine(builder.AppHostDirectory, "..", "vectorstore.db"));
```

The SQLite vector database is shared between the Ingestion service (writes embeddings) and the
Agent Worker (reads for search). Using `WithEnvironment` passes the same path to both, ensuring
they point at the same file. The mock documents are embedded in the Ingestion project's `data/`
directory and copied to the build output automatically.

#### Ingestion Service

```csharp
var ingestion = builder.AddProject<Projects.ContosoSupport_Ingestion>(
    "ingestion")
    .WithReference(openai)       // needs OpenAI for embeddings
    .WithEnvironment("VECTOR_DB_PATH", vectorDbPath);
```

The ingestion worker reads product documents from its embedded `data/` directory, generates embeddings via
`text-embedding-3-small`, and stores them in the SQLite vector database. It scans all subdirectories
and runs once at startup to populate the knowledge base.

#### The Python Service

```csharp
var pythonSentiment = builder.AddUvicornApp(
    "sentiment-agent", "../PythonSentiment", "src.main:app")
    .WithUv()
    .WithEndpoint("http", endpoint => endpoint.Port = 5200);
```

Aspire doesn't just orchestrate .NET projects. `AddUvicornApp` launches a Python FastAPI service
with Uvicorn as the ASGI server. `WithUv()` uses the `uv` package manager to handle Python
dependencies. `.WithEndpoint("http", ...)` configures the existing HTTP endpoint's target port.
The service participates in the same service discovery and health check infrastructure as .NET projects.

#### Agent Worker — The Hub (Lines 28–33)

```csharp
var agentWorker = builder.AddProject<Projects.ContosoSupport_AgentWorker>(
    "agent-worker")
    .WithReference(openai)            // for LLM calls
    .WithReference(mcpServer)         // for order/warranty tools
    .WithReference(pythonSentiment)   // for sentiment analysis
    .WithEnvironment("VECTOR_DB_PATH", vectorDbPath)
    .WaitFor(ingestion);              // don't start until data is ingested
```

`.WithReference()` does two things: (1) injects connection information as configuration, and
(2) establishes a **dependency** so Aspire knows the startup order. `.WaitFor(ingestion)` is
an explicit ordering constraint — the agent worker won't start until ingestion has completed
its health check.

#### Blazor Frontend (Lines 36–38)

```csharp
builder.AddProject<Projects.ContosoSupport_Web>("web")
    .WithReference(agentWorker)
    .WaitFor(agentWorker);
```

The web frontend only needs to know about the agent worker. Aspire injects the agent worker's
URL, and the web project connects to it as an OpenAI-compatible endpoint. The end user never
interacts with the other services directly.

---

## Service Discovery: No Hardcoded URLs

When the Agent Worker needs to call the Python sentiment service, it doesn't use
`http://localhost:5123`. It uses the **service name**:

```csharp
builder.Services.AddHttpClient("sentiment-agent", client =>
{
    client.BaseAddress = new Uri("https+http://sentiment-agent");
});
```

At runtime, Aspire's service discovery handler intercepts the `https+http://` scheme and resolves
`"sentiment-agent"` to the actual address. Similarly, the Blazor frontend resolves `"agent-worker"`:

```csharp
var agentWorkerUrl = builder.Configuration
    .GetConnectionString("agent-worker")
    ?? "http://agent-worker";
```

This is configured automatically via `AddServiceDefaults()`, which every service calls:

```csharp
builder.Services.ConfigureHttpClientDefaults(http =>
{
    http.AddStandardResilienceHandler();  // retries, circuit breakers
    http.AddServiceDiscovery();           // resolve names → addresses
});
```

**The result**: services reference each other by name, and Aspire handles address resolution,
retries, and circuit breaking.

---

## ServiceDefaults: OpenTelemetry with AI Trace Sources

Every service in the solution references `ContosoSupport.ServiceDefaults`, which configures
OpenTelemetry tracing, metrics, and health checks. The key section for AI observability:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics =>
    {
        metrics.AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddRuntimeInstrumentation()
            .AddMeter("Experimental.Microsoft.Extensions.AI");
    })
    .WithTracing(tracing =>
    {
        tracing.AddSource(builder.Environment.ApplicationName)
            .AddAspNetCoreInstrumentation(tracing =>
                tracing.Filter = context =>
                    !context.Request.Path.StartsWithSegments("/health")
                    && !context.Request.Path.StartsWithSegments("/alive")
            )
            .AddHttpClientInstrumentation()
            .AddSource("Experimental.Microsoft.Extensions.AI")
            .AddSource("Experimental.Microsoft.Extensions.DataIngestion");
    });
```

### Why these trace sources matter

- **`Experimental.Microsoft.Extensions.AI`** — Captures every LLM call: prompts, completions,
  token counts, latency, and tool invocations. This is how you see exactly what the research agent
  asked the LLM and what it got back.
- **`Experimental.Microsoft.Extensions.DataIngestion`** — Traces the ingestion pipeline: document
  chunking, embedding generation, and vector store writes.
- **Health check filtering** — The `tracing.Filter` excludes `/health` and `/alive` endpoints from
  traces, keeping the Aspire dashboard clean of noise from health check polling.

The `AddServiceDefaults()` method also wires up health checks used by the dashboard:

```csharp
public static TBuilder AddDefaultHealthChecks<TBuilder>(
    this TBuilder builder) where TBuilder : IHostApplicationBuilder
{
    builder.Services.AddHealthChecks()
        .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);
    return builder;
}
```

And maps the health endpoints for the Aspire orchestrator to poll:

```csharp
public static WebApplication MapDefaultEndpoints(this WebApplication app)
{
    if (app.Environment.IsDevelopment())
    {
        app.MapHealthChecks("/health");
        app.MapHealthChecks("/alive", new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains("live")
        });
    }
    return app;
}
```

---

## Why Aspire Matters

### Before Aspire

```bash
# Terminal 1
cd PythonSentiment && uv run uvicorn src.main:app --port 5010

# Terminal 2
cd ContosoSupport.McpServer && dotnet run --urls http://localhost:5020

# Terminal 3
cd ContosoSupport.Ingestion && VECTOR_DB_PATH=../vectorstore.db dotnet run

# (wait for ingestion to finish...)

# Terminal 4
cd ContosoSupport.AgentWorker && VECTOR_DB_PATH=../vectorstore.db \
  SENTIMENT_URL=http://localhost:5010 MCP_URL=http://localhost:5020 dotnet run

# Terminal 5
cd ContosoSupport.Web && AGENT_URL=http://localhost:5030 dotnet run

# Terminal 6 (optional)
# Open browser, pray everything connected correctly
```

### After Aspire

```bash
# With Aspire CLI
aspire run

# Or with dotnet CLI
dotnet run --project ContosoSupport.AppHost
```

That's it. One command:
- Starts all 5 services + connects to Azure OpenAI
- Waits for ingestion to complete before starting the agent worker
- Waits for the agent worker before starting the web frontend
- Injects all connection strings and URLs automatically
- Opens the Aspire dashboard with distributed traces, logs, and metrics
- Manages the Python virtual environment and dependencies

---

## Key Concepts

- **AppHost as manifest** — The AppHost declares the entire distributed system: services,
  dependencies, connection strings, and startup order — all in one file.
- **Service discovery** — Services reference each other by name (`"sentiment-agent"`,
  `"agent-worker"`). Aspire resolves names to addresses at runtime.
- **`.WaitFor()` ordering** — Explicit startup dependencies ensure services start in the right
  order. The agent worker waits for ingestion; the web waits for the agent worker.
- **Polyglot orchestration** — `AddUvicornApp` + `WithUv` manages Python services alongside
  .NET projects with the same lifecycle, health checks, and discovery.
- **AI-aware telemetry** — The `Experimental.Microsoft.Extensions.AI` trace source captures every
  LLM call, tool invocation, and agent interaction in the distributed trace.
- **One command** — `aspire run` (or `dotnet run --project ContosoSupport.AppHost`) replaces 5 terminals, a dozen
  environment variables, and a README with setup instructions.
