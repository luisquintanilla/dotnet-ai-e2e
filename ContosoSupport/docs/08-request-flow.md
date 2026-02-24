# End-to-End: One Customer Message Through the System

> **Follow a single frustrated customer message through 6 services, 2 languages, and 3 AI models — from keystroke to empathetic resolution in ~3 seconds.**

---

## The Message

A customer opens the Contoso Support chat and types:

> _"My X500 headphones stopped working after 2 months. This is really frustrating. I want a replacement."_

Here's exactly what happens, service by service, in chronological order.

---

## Step 1: Blazor Web → AgentWorker

**Service**: `ContosoSupport.Web` (Blazor Server)
**Time**: ~5ms

The Blazor frontend captures the message and sends it to the Agent Worker. The connection is an
OpenAI-compatible chat completions API, configured via Aspire service discovery:

```csharp
// Register named HttpClient for Aspire service discovery
builder.Services.AddHttpClient("agent-worker");

// Build ChatClient that routes through Aspire's service discovery
builder.Services.AddSingleton<ChatClient>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    var httpClient = factory.CreateClient("agent-worker");
    return new ChatClient(
        model: "support-workflow",
        credential: new ApiKeyCredential("not-needed"),
        options: new OpenAIClientOptions
        {
            Endpoint = new Uri(httpClient.BaseAddress!, "/v1/"),
            Transport = new HttpClientPipelineTransport(httpClient)
        });
});
```

The Blazor app doesn't know about agents, workflows, or Python services. It just calls
`IChatClient.GetResponseAsync()` like it's talking to any chat API. The `"support-workflow"`
model name tells the Agent Worker which workflow to run. The `HttpClientPipelineTransport`
ensures Aspire's service discovery resolves the `agent-worker` URL correctly.

**What's on the wire**: `POST /v1/chat/completions` with the user message.

---

## Step 2: AgentWorker Starts the Workflow

**Service**: `ContosoSupport.AgentWorker`
**Time**: ~2ms

The Agent Worker receives the request via `MapOpenAIChatCompletions()` and routes it to the
`support-workflow` — a sequential pipeline defined in `Program.cs`:

```csharp
var supportWorkflow = builder.AddWorkflow(
    "support-workflow", (sp, key) =>
{
    var research = sp.GetRequiredKeyedService<AIAgent>("research");
    var sentiment = sp.GetRequiredKeyedService<AIAgent>("sentiment");
    var response = sp.GetRequiredKeyedService<AIAgent>("response");

    var concurrentStep = AgentWorkflowBuilder.BuildConcurrent(
        "research-and-sentiment", [research, sentiment]);

    var concurrentAgent = concurrentStep
        .AsAIAgent(name: "research-and-sentiment");
    return AgentWorkflowBuilder.BuildSequential(
        key, [concurrentAgent, response]);
}).AddAsAIAgent();
```

The workflow has two phases:

```
Phase 1 (concurrent):  Research ─┐
                                  ├─ JOIN ─→ Phase 2: Response
                       Sentiment ─┘
```

Both the Research and Sentiment agents start **simultaneously**.

---

## Step 3: FORK — Research + Sentiment Run Concurrently

### Step 3a: Research Agent → Vector Search → Product Knowledge

**Service**: `ContosoSupport.AgentWorker` (research agent) → SQLite vector store
**Time**: ~800ms (LLM reasoning + vector search)

The research agent receives the customer message and its instructions tell it to always search
before answering:

```csharp
builder.Services.AddAIAgent(
    "research",
    instructions: "Search Contoso product documentation to find info " +
        "relevant to the customer's question. Focus on product specs, " +
        "troubleshooting, and policy details. " +
        "Always call the search tool before answering.",
    description: "Searches Contoso product documentation",
    chatClientServiceKey: null)
    .WithAITool(sp =>
    {
        var vectorCollection = sp.GetRequiredService<
            VectorStoreCollection<string, IngestedChunk>>();

        async Task<IEnumerable<string>> SearchDocuments(string query)
        {
            var results = vectorCollection
                .SearchAsync(query, top: 3);
            return await results
                .Select(r => $"[{r.Record.DocumentId}]: {r.Record.Text}")
                .ToListAsync();
        }

        return AIFunctionFactory.Create(SearchDocuments,
            name: "search_documents");
    });
```

The agent calls `search_documents("X500 headphones stopped working replacement")` which performs
a semantic vector search against the SQLite vector store. The embedding model
(`text-embedding-3-small`) converts the query to a vector, and the top 3 matching chunks are
returned:

```
Result 1: [X500-specs] Contoso X500 Headphones — Active Noise Cancellation,
           30hr battery, Bluetooth 5.3, 40mm drivers, $199, 90-day warranty
Result 2: [warranty-policy] Standard warranty: 90 days from purchase.
           Premium members receive 90-day extension (180 days total)...
Result 3: [X500-troubleshooting] Factory reset: hold power + volume down
           for 10 seconds. Re-pair Bluetooth. Check firmware update...
```

The research agent formats these results as a chat message and completes.

### Step 3b: Sentiment Agent → Python → NEGATIVE (0.94)

**Service**: `ContosoSupport.AgentWorker` (SentimentProxyAgent) → `PythonSentiment` (FastAPI)
**Time**: ~50ms

Concurrently, the Sentiment Proxy Agent extracts the user message and sends it to the Python
service:

```csharp
protected override async Task<AgentResponse> RunCoreAsync(
    IEnumerable<ChatMessage> messages, ...)
{
    var userMessage = messages
        .LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";

    var response = await httpClient.PostAsJsonAsync("/analyze",
        new { text = userMessage }, cancellationToken);

    var result = await response.Content
        .ReadFromJsonAsync<SentimentResult>(...);

    var sentimentMessage = new ChatMessage(ChatRole.Assistant,
        $"[SENTIMENT ANALYSIS] Label: {result?.Label}, " +
        $"Confidence: {result?.Score:F2}");

    return new AgentResponse([sentimentMessage]);
}
```

**HTTP request**: `POST https+http://sentiment-agent/analyze` (resolved via Aspire service discovery)
```json
{ "text": "My X500 headphones stopped working after 2 months. This is really frustrating. I want a replacement." }
```

The Python service runs the HuggingFace `distilbert` classifier:

```python
@app.post("/analyze", response_model=AnalyzeResponse)
async def analyze(request: AnalyzeRequest):
    result = sentiment_pipeline(request.text)
    return AnalyzeResponse(
        label=result[0]["label"],
        score=result[0]["score"],
    )
```

**HTTP response**:
```json
{ "label": "NEGATIVE", "score": 0.9987 }
```

The proxy agent wraps this as: `[SENTIMENT ANALYSIS] Label: NEGATIVE, Confidence: 1.00`

---

## Step 4: JOIN — Results Combined

**Time**: ~0ms (just message concatenation)

Both agents complete. The concurrent step collects their outputs. The message history now
contains:

```
User:      "My X500 headphones stopped working after 2 months..."
Research:  "[X500-specs]: ... 90-day warranty ... [warranty-policy]: ... 
            Premium members receive 90-day extension ..."
Sentiment: "[SENTIMENT ANALYSIS] Label: NEGATIVE, Confidence: 1.00"
```

This combined context is passed to the Response Agent.

---

## Step 5: Response Agent → MCP Tools → Resolution

**Service**: `ContosoSupport.AgentWorker` (response agent) → `ContosoSupport.McpServer`
**Time**: ~2000ms (LLM reasoning + 2 tool calls)

The response agent has the combined context and its instructions:

```csharp
builder.Services.AddAIAgent(
    "response",
    instructions: """
        You are the customer-facing Contoso Electronics support agent.
        Use context from previous agents (research results and sentiment
        analysis). If sentiment is NEGATIVE, be empathetic, acknowledge
        frustration, and prioritize speed. Take action using your tools
        to look up orders, check warranties, and initiate replacements.
        Always be helpful, professional, and action-oriented.
        """,
    description: "Customer-facing support agent with order/warranty tools",
    chatClientServiceKey: null);
```

The LLM sees the NEGATIVE sentiment and the product context. It decides to take action:

### Tool Call 1: `check_warranty(orderId: "ORD-2025-1001")`

The MCP server looks up the order and calculates warranty status:

```csharp
public static object CheckWarranty(string orderId)
{
    var order = MockData.Orders
        .FirstOrDefault(o => o.OrderId == orderId);
    var customer = MockData.Customers
        .FirstOrDefault(c => c.Email == order.Email);
    var baseDays = MockData.WarrantyDays
        .GetValueOrDefault(order.ProductId, 90);
    var bonusDays = customer?.IsPremium == true
        ? MockData.PremiumExtensionDays : 0;
    var totalDays = baseDays + bonusDays;
    var expiryDate = order.PurchaseDate.AddDays(totalDays);
    var isActive = DateOnly.FromDateTime(DateTime.Today) <= expiryDate;

    return new { order.OrderId, order.ProductName,
        WarrantyDays = totalDays, PremiumBonus = bonusDays > 0,
        ExpiryDate = expiryDate.ToString("yyyy-MM-dd"),
        IsActive = isActive,
        Status = isActive ? "WARRANTY ACTIVE" : "WARRANTY EXPIRED" };
}
```

**Result**: `WARRANTY ACTIVE` — Jane is a premium member (90 + 90 = 180 day warranty).

### Tool Call 2: `initiate_replacement(orderId: "ORD-2025-1001")`

```csharp
public static object InitiateReplacement(string orderId)
{
    var trackingNumber = $"TRK-2026-{Random.Shared.Next(10000, 99999)}";
    return new { order.OrderId, order.ProductName,
        ReplacementStatus = "APPROVED",
        TrackingNumber = trackingNumber,
        EstimatedDelivery = "3-5 business days",
        Instructions = "Please return the defective unit using the " +
            "prepaid shipping label sent to your email." };
}
```

**Result**: Replacement APPROVED, tracking number generated.

---

## Step 6: Response Streams Back to Blazor

**Time**: ~200ms (streaming tokens)

The response agent composes a final message using all the context: research results, sentiment
analysis, and tool call results. The response streams back through the OpenAI-compatible API
to the Blazor frontend:

> _I'm really sorry to hear about the trouble with your X500 headphones — I completely understand
> how frustrating that must be, especially after just 2 months. Let me help you get this resolved
> right away._
>
> _Great news: I've checked your warranty and it's still active (you have 180 days of coverage
> as a premium member). I've already initiated a replacement for you:_
>
> - _**Tracking number**: TRK-2026-47823_
> - _**Estimated delivery**: 3-5 business days_
> - _**Return**: A prepaid shipping label has been sent to your email for the defective unit_
>
> _Is there anything else I can help you with?_

---

## The Full Trace: Timing and Concurrency

```
Time (ms)  Service              Action
─────────────────────────────────────────────────────────────────────
  0        Blazor Web           User sends message
  5        Agent Worker         Receives POST /v1/chat/completions
  7        Agent Worker         Workflow starts, FORK begins
            │
            ├─── Research Agent
            │     10             → LLM: "What should I search for?"
            │     150            → Tool: search_documents(query)
            │     200            → Vector search returns 3 chunks
            │     250            → LLM: formats research summary
            │     800            ✓ Research complete
            │
            ├─── Sentiment Agent (concurrent)
            │     10             → HTTP POST /analyze
            │     15             → Python: distilbert inference
            │     50             ✓ Sentiment complete (NEGATIVE, 1.00)
            │
  800       Agent Worker         JOIN — both agents done
  810       Response Agent       Receives combined context
  900                            → LLM: reasons about sentiment + research
  1200                           → Tool: check_warranty("ORD-2025-1001")
  1210      MCP Server           → WARRANTY ACTIVE (180 days, premium)
  1300                           → Tool: initiate_replacement("ORD-2025-1001")
  1310      MCP Server           → APPROVED, TRK-2026-47823
  1500                           → LLM: composes final response
  1800                           → Streaming tokens begin
  3000      Blazor Web           Response fully rendered
─────────────────────────────────────────────────────────────────────
```

### What the distributed trace shows in the Aspire dashboard

```
[web] POST /chat ─────────────────────────────────────────── 3000ms
  └─[agent-worker] POST /v1/chat/completions ─────────────── 2993ms
      ├─[research-and-sentiment] concurrent ──────────────── 800ms
      │   ├─[research] GPT-4.1 chat.completions ──────────── 780ms
      │   │   └─ search_documents() ──────────────────────── 50ms
      │   └─[sentiment] POST http://sentiment-agent/analyze ─ 45ms
      └─[response] GPT-4.1 chat.completions ──────────────── 2100ms
          ├─ check_warranty() → mcp-server ───────────────── 10ms
          └─ initiate_replacement() → mcp-server ─────────── 8ms
```

Every span is captured by the `Experimental.Microsoft.Extensions.AI` OpenTelemetry source
configured in ServiceDefaults. You can see token counts, prompts, tool calls, and latency for
every step.

---

## The Punchline

From one customer message, the system:

1. **Searched** product documentation using vector embeddings (Research Agent)
2. **Classified** sentiment using a local ML model — no LLM needed (Python + HuggingFace)
3. **Ran both concurrently** — sentiment finished in 50ms, didn't wait for the 800ms research
4. **Checked warranty** via MCP tools — calculated premium member extension automatically
5. **Initiated replacement** — generated tracking number, sent return instructions
6. **Composed an empathetic response** — because it knew the customer was frustrated

The customer got an **empathetic, accurate, and actionable** response. Not a generic "I'm sorry
to hear that." Not a hallucinated policy. A real resolution with a tracking number, grounded in
actual product data, delivered in ~3 seconds.

**That's what the 8 layers of this architecture produce**: the right AI model for each task, the
right tools for each action, and the right tone for each customer.

---

## Key Concepts

- **OpenAI-compatible API** — The Blazor frontend talks to the agent workflow using standard
  `IChatClient`, completely unaware of the multi-agent system behind it.
- **Fork/join concurrency** — Research and Sentiment agents run in parallel. The slower agent
  (Research, ~800ms) determines the wall-clock time; Sentiment (50ms) is effectively free.
- **Context accumulation** — Each agent adds to the message history. The Response Agent sees
  everything: the user's message, research results, and sentiment analysis.
- **Tool-augmented reasoning** — The Response Agent doesn't just *know* the warranty is active.
  It *checks* via `check_warranty()` and *acts* via `initiate_replacement()`.
- **Empathy from data** — The system doesn't guess the customer's mood. It measures it
  (NEGATIVE, 1.00 confidence) and adjusts its tone accordingly.
- **Full observability** — Every step appears in the Aspire distributed trace. You can see
  exactly why the agent said what it said, and how long each step took.
