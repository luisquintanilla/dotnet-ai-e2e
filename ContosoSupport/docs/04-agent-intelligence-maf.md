# Layer 4: Microsoft Agent Framework — Intelligent Orchestration

> MAF coordinates three specialized agents — Research, Sentiment, and Response — in a concurrent→sequential workflow that searches docs, analyzes tone, and takes action in a single pass.

## The Problem

A single LLM call can't do everything well. Consider a frustrated customer asking about a broken
product:

> "This is the THIRD time I'm calling about this garbage product!!! My X500 headphones keep
> disconnecting and nobody has helped me!"

To handle this properly, the system needs to simultaneously:
1. **Search** product documentation for X500 troubleshooting steps
2. **Detect** that the customer is frustrated (NEGATIVE sentiment, high confidence)
3. **Respond** with empathy, provide troubleshooting info, check warranty, and offer a replacement

Doing all three in one prompt leads to confused, mediocre responses. The model tries to search AND
empathize AND take action, and does none well. You need specialized agents that each excel at one
thing, coordinated by a workflow.

## How MAF Solves It

The Microsoft Agent Framework (MAF) provides:
- **`AIAgent`** — A base class for agents with instructions, tools, and an `IChatClient`
- **`AgentWorkflowBuilder`** — Combinators for composing agents into concurrent and sequential flows
- **`MapOpenAIChatCompletions`** — Expose any workflow as an OpenAI-compatible HTTP API

### Workflow Topology

```
  Customer message: "My X500 headphones keep disconnecting!"
                              │
                    ┌─────────┴──────────┐
                    │                    │
              ┌─────▼─────┐      ┌──────▼───────┐
              │  Research  │      │  Sentiment   │
              │   Agent    │      │   Proxy      │    ← Concurrent step
              │            │      │   Agent      │      (run in parallel)
              │ LLM + Vec  │      │ HTTP → Python│
              │ search     │      │ HuggingFace  │
              └─────┬──────┘      └──────┬───────┘
                    │                    │
                    └─────────┬──────────┘
                              │
                    ┌─────────▼──────────┐
                    │    Response Agent   │    ← Sequential step
                    │                    │      (runs after both complete)
                    │  LLM + MCP tools   │
                    │  (orders/warranty)  │
                    └────────────────────┘
                              │
                    Customer-facing answer
                    with empathy + actions
```

Research and Sentiment run **concurrently** — there's no dependency between searching docs and
analyzing tone. The Response agent runs **sequentially** after both complete, because it needs
their outputs to craft a response.

### Agent Registration

All three agents are registered in `AgentWorker/Program.cs`:

**Research Agent** — LLM-powered with a vector search tool:

```csharp
// From AgentWorker/Program.cs
builder.Services.AddAIAgent(
    "research",
    instructions: "Search Contoso product documentation to find info relevant " +
                  "to the customer's question. Focus on product specs, " +
                  "troubleshooting, and policy details. " +
                  "Always call the search tool before answering.",
    description: "Searches Contoso product documentation",
    chatClientServiceKey: null)
    .WithAITool(sp =>
    {
        var vectorCollection = sp.GetRequiredService<
            VectorStoreCollection<string, IngestedChunk>>();

        [Description("Searches Contoso product documentation")]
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
```

Key design decisions:
- `chatClientServiceKey: null` — Uses the default `IChatClient` (gpt-4.1 with middleware)
- `"Always call the search tool before answering"` — The instruction forces the agent to ground
  its response in actual documentation rather than making things up
- `top: 3` — Returns the three most relevant chunks to stay within context limits
- The tool is registered via `.WithAITool()` using a service provider factory, so it has access
  to DI services like the vector store collection

**Sentiment Proxy Agent** — Custom `AIAgent` subclass (no LLM):

```csharp
// From AgentWorker/Program.cs
builder.Services.AddAIAgent("sentiment", (sp, key) =>
{
    var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
    var httpClient = httpClientFactory.CreateClient("sentiment-agent");
    return new SentimentProxyAgent(httpClient);
});
```

This is the only agent that doesn't use an LLM. It delegates to the Python service via HTTP.

**Response Agent** — LLM-powered with MCP tools:

```csharp
// From AgentWorker/Program.cs
builder.Services.AddAIAgent(
    "response",
    instructions: """
        You are the customer-facing Contoso Electronics support agent.
        Use context from previous agents (research results and sentiment analysis).
        If sentiment is NEGATIVE, be empathetic, acknowledge frustration,
        and prioritize speed.
        Take action using your tools to look up orders, check warranties,
        and initiate replacements.
        Always be helpful, professional, and action-oriented.
        """,
    description: "Customer-facing support agent with order/warranty tools",
    chatClientServiceKey: null);
```

The Response agent's instructions explicitly reference the other agents' outputs — it knows to
look for sentiment labels and research results in the conversation history.

### Workflow Composition

The three agents are wired into the concurrent→sequential workflow:

```csharp
// From AgentWorker/Program.cs
var supportWorkflow = builder.AddWorkflow("support-workflow", (sp, key) =>
{
    var research = sp.GetRequiredKeyedService<AIAgent>("research");
    var sentiment = sp.GetRequiredKeyedService<AIAgent>("sentiment");
    var response = sp.GetRequiredKeyedService<AIAgent>("response");

    var concurrentStep = AgentWorkflowBuilder.BuildConcurrent(
        "research-and-sentiment", [research, sentiment]);

    var concurrentAgent = concurrentStep.AsAIAgent(
        name: "research-and-sentiment");
    return AgentWorkflowBuilder.BuildSequential(
        key, [concurrentAgent, response]);
}).AddAsAIAgent();
```

Step by step:
1. Resolve all three agents from DI by their keyed service names
2. `BuildConcurrent()` creates a step that runs Research and Sentiment in parallel
3. `.AsAIAgent()` wraps the concurrent step as an `AIAgent` so it can participate in sequences
4. `BuildSequential()` chains the concurrent step → Response agent
5. `.AddAsAIAgent()` registers the entire workflow as a named agent in DI

### The SentimentProxyAgent

This custom `AIAgent` subclass proves that agents don't need to be LLM-powered:

```csharp
// From AgentWorker/Agents/SentimentProxyAgent.cs
public class SentimentProxyAgent(HttpClient httpClient) : AIAgent
{
    public override string Name => "sentiment";
    public override string? Description =>
        "Analyzes customer sentiment via Python HuggingFace service";

    protected override async Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var userMessage = messages
            .LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";

        var response = await httpClient.PostAsJsonAsync("/analyze",
            new { text = userMessage }, cancellationToken);
        response.EnsureSuccessStatusCode();

        var result = await response.Content
            .ReadFromJsonAsync<SentimentResult>(
                cancellationToken: cancellationToken);

        var sentimentMessage = new ChatMessage(ChatRole.Assistant,
            $"[SENTIMENT ANALYSIS] Label: {result?.Label}, " +
            $"Confidence: {result?.Score:F2}");

        return new AgentResponse([sentimentMessage]);
    }

    private record SentimentResult(string Label, double Score);
}
```

Design decisions:
- **Extends `AIAgent`** — Plugs into MAF workflows like any other agent
- **No `IChatClient`** — Uses `HttpClient` to call the Python FastAPI service
- **Formats output as `ChatMessage`** — The `[SENTIMENT ANALYSIS]` prefix makes the output
  easily identifiable by the Response agent downstream
- **Extracts only the last user message** — Sentiment is analyzed on the customer's words, not
  the full conversation history
- **Streaming delegates to non-streaming** — `RunCoreStreamingAsync` calls `RunCoreAsync` and
  yields the result as a single update, since HTTP sentiment analysis is already fast

### The Python Sentiment Service

The `SentimentProxyAgent` calls a FastAPI service running HuggingFace's `distilbert`:

```python
# From PythonSentiment/src/main.py
app = FastAPI(title="Contoso Sentiment Analyzer", lifespan=lifespan)

@app.post("/analyze", response_model=AnalyzeResponse)
async def analyze(request: AnalyzeRequest):
    result = sentiment_pipeline(request.text)
    return AnalyzeResponse(
        label=result[0]["label"],   # "POSITIVE" or "NEGATIVE"
        score=result[0]["score"],   # confidence 0.0-1.0
    )
```

Why Python instead of a .NET sentiment library? HuggingFace's `transformers` library and PyTorch
ecosystem have the best pre-trained sentiment models. Rather than porting the model to .NET, the
demo wraps it in a FastAPI service and connects it via Aspire service discovery — proving that
polyglot architectures work seamlessly.

### Exposing the Workflow as an API

The final piece: making the workflow callable from the Web frontend:

```csharp
// From AgentWorker/Program.cs
app.MapOpenAIChatCompletions(supportWorkflow, path: "/v1/chat/completions");
```

`MapOpenAIChatCompletions` exposes the workflow as an OpenAI-compatible chat completions API.
The explicit `path` parameter ensures the endpoint is at `/v1/chat/completions` — matching what
the OpenAI SDK expects. The Web frontend connects via `HttpClientPipelineTransport` for Aspire
service discovery, using `"support-workflow"` as the model name. This means:

- The Web project doesn't know about MAF, agents, or workflows
- It just sees an `IChatClient` that happens to be backed by a multi-agent system
- You could swap the entire backend for a single LLM and the frontend wouldn't change

### HTTP Client Registration for Python Service

The Python service is connected via Aspire's service discovery:

```csharp
// From AgentWorker/Program.cs
builder.Services.AddHttpClient("sentiment-agent", client =>
{
    client.BaseAddress = new Uri("https+http://sentiment-agent");
});
```

The `"sentiment-agent"` name matches the Aspire resource name. The `https+http://` scheme
tells Aspire's service discovery to resolve the actual endpoint URL. Aspire's service discovery
resolves `http://sentiment-agent` to the actual Python service URL at runtime.

## Key Concepts

- **Agents are specialized** — Each agent has one job: search docs, analyze sentiment, or respond to customers
- **Workflow topology matters** — Concurrent steps save latency; sequential steps preserve data dependencies
- **`AIAgent` is extensible** — The `SentimentProxyAgent` proves agents can wrap any logic, not just LLM calls
- **`BuildConcurrent()` + `BuildSequential()`** — MAF's combinators compose like building blocks; nest them for complex topologies
- **`MapOpenAIChatCompletions`** — Any workflow becomes an OpenAI-compatible API endpoint, consumable by any `IChatClient`
- **Polyglot via HTTP** — Python's ML ecosystem is accessible from .NET through simple HTTP calls and Aspire service discovery
- **Instructions reference each other** — The Response agent's prompt explicitly mentions "research results and sentiment analysis" from upstream agents
