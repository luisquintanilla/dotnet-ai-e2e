# Layer 1: Microsoft.Extensions.AI — The Foundation

> MEAI provides `IChatClient` and `IEmbeddingGenerator`, vendor-neutral abstractions that let every service in this demo talk to AI models without coupling to a specific SDK.

## The Problem

Imagine you build a support chatbot using the Azure OpenAI SDK directly. Your code is full of
`ChatCompletionsClient`, `ChatCompletionsOptions`, and Azure-specific types. Six months later,
your team wants to:

- **Run locally** with Ollama during development (no cloud costs)
- **Switch to Anthropic** for one workload that performs better on Claude
- **Add telemetry** to every LLM call without touching business logic
- **Add function invocation** middleware for tool calling

With direct SDK usage, every change means rewriting code in every service. You're locked in — not
to one provider, but to one provider's SDK surface area.

This is the vendor lock-in problem, and it's the reason `Microsoft.Extensions.AI` exists.

## How MEAI Solves It

MEAI defines two core abstractions:

```
┌────────────────────────────────────────────────────────┐
│                    Your Application                     │
│                                                        │
│   IChatClient          IEmbeddingGenerator<T,E>        │
│       │                        │                       │
│       ▼                        ▼                       │
│  ┌─────────┐  ┌─────────┐  ┌──────────────────────┐   │
│  │ Function│  │OpenTele- │  │  Provider-specific   │   │
│  │Invoc.   │  │metry    │  │  implementation       │   │
│  │Middleware│  │Middleware│  │  (Azure, Ollama, etc)│   │
│  └────┬────┘  └────┬────┘  └──────────────────────┘   │
│       └──────┬─────┘                                   │
│              ▼                                         │
│  ┌──────────────────────┐                              │
│  │  Azure OpenAI SDK    │  ← only thing that changes   │
│  │  (or Ollama, etc.)   │    when you swap providers   │
│  └──────────────────────┘                              │
└────────────────────────────────────────────────────────┘
```

- **`IChatClient`** — Send messages to an LLM and get responses. Supports streaming, tool calls,
  and structured output. Any provider implements this interface.
- **`IEmbeddingGenerator<string, Embedding<float>>`** — Generate vector embeddings from text.
  Used by the ingestion pipeline and vector search.
- **Middleware pipeline** — Decorators that wrap any `IChatClient` to add cross-cutting concerns
  like function invocation, OpenTelemetry tracing, logging, or caching.

## How the Demo Uses It

### AgentWorker: Full Pipeline with Middleware

The `AgentWorker` registers `IChatClient` with the Azure OpenAI Aspire integration, then layers
on middleware for function invocation (tool calling) and OpenTelemetry:

```csharp
// From AgentWorker/Program.cs
var openai = builder.AddAzureOpenAIClient("openai");
openai.AddChatClient("gpt-4.1")
    .UseFunctionInvocation()
    .UseOpenTelemetry(configure: c =>
        c.EnableSensitiveData = builder.Environment.IsDevelopment());
openai.AddEmbeddingGenerator("text-embedding-3-small");
```

What's happening here:

1. `AddAzureOpenAIClient("openai")` — Connects to Azure OpenAI using Aspire's connection string
   named `"openai"`. No hardcoded endpoints or keys.
2. `AddChatClient("gpt-4.1")` — Registers an `IChatClient` backed by the `gpt-4.1` deployment.
3. `.UseFunctionInvocation()` — Adds middleware that automatically invokes functions when the LLM
   requests tool calls. Without this, you'd have to manually parse tool-call responses and
   dispatch them yourself.
4. `.UseOpenTelemetry()` — Adds middleware that emits traces for every LLM call — model, tokens,
   latency, and (in development) the actual prompts and responses.
5. `AddEmbeddingGenerator("text-embedding-3-small")` — Registers `IEmbeddingGenerator` for the
   embedding model, used by vector search in the Research agent.

### Web Frontend: IChatClient via OpenAI-Compatible API

The Blazor frontend doesn't talk to Azure OpenAI directly. It connects to the `AgentWorker`
service, which exposes the MAF workflow as an OpenAI-compatible HTTP API:

```csharp
// From Web/Program.cs
var agentWorkerUrl = builder.Configuration.GetConnectionString("agent-worker")
    ?? builder.Configuration["services:agent-worker:http:0"]
    ?? "http://agent-worker";
var openAiClient = new OpenAIClient(
    new ApiKeyCredential("not-needed"),
    new OpenAIClientOptions { Endpoint = new Uri(agentWorkerUrl) });
builder.Services.AddChatClient(
    openAiClient.GetChatClient("support-workflow").AsIChatClient())
    .UseOpenTelemetry();
```

The key insight: **the Web project doesn't know or care that it's talking to a multi-agent
workflow**. It just sees an `IChatClient`. The `OpenAIClient` is pointed at the AgentWorker's URL
instead of Azure OpenAI's URL. The `"support-workflow"` model name maps to the MAF workflow name.
The `.AsIChatClient()` call wraps the OpenAI SDK client in the MEAI abstraction.

### Ingestion Worker: Embedding Generation

The ingestion service only needs embeddings, not chat. It registers just the embedding generator:

```csharp
// From Ingestion/Program.cs
var openai = builder.AddAzureOpenAIClient("openai");
openai.AddEmbeddingGenerator("text-embedding-3-small");
```

Same pattern, same Aspire integration, same `"openai"` connection string — but only the embedding
capability is used. The `IEmbeddingGenerator` is then consumed by the `SemanticSimilarityChunker`
to split documents into semantically coherent chunks.

### Evaluation: Direct OpenAI Client for the Judge

The evaluation tests use `IChatClient` as the judge LLM — the same abstraction used everywhere
else:

```csharp
// From Evaluation/WorkflowEvaluationTests.cs
var openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey),
    new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
IChatClient judgeChatClient = openAiClient.GetChatClient("gpt-4.1").AsIChatClient();
```

Even the evaluator framework builds on `IChatClient`. The six evaluators (Relevance, Groundedness,
Coherence, Fluency, Completeness, Retrieval) all use this interface internally to send evaluation
prompts to the judge model.

## Why This Matters

The decision to build everything on MEAI abstractions has compounding benefits:

```
  Service            Uses IChatClient?    Uses IEmbeddingGenerator?
  ─────────────────  ──────────────────   ─────────────────────────
  AgentWorker        ✓ (via MAF)          ✓ (vector search)
  Ingestion          ✗                    ✓ (chunk embeddings)
  Web                ✓ (chat UI)          ✗
  Evaluation         ✓ (judge LLM)        ✗
  MCP Server         ✗                    ✗
  Python Sentiment   ✗ (not .NET)         ✗
```

Four of the six services use MEAI. If you wanted to swap Azure OpenAI for another provider, you'd
change the DI registration in each service's `Program.cs` — and nothing else. The agents, the
pipeline, the evaluators, and the Blazor chat component would all work unchanged.

This is the foundation that every other layer builds on:

- **MAF agents** receive an `IChatClient` — they don't create their own
- **Data Ingestion** uses `IEmbeddingGenerator` through the chunker — it doesn't embed manually
- **Vector Data** auto-embeds via `IEmbeddingGenerator` when you set `Vector => Text`
- **Evaluation** uses `IChatClient` for the judge — swap the model, reuse the evaluators

## Key Concepts

- **`IChatClient` is the `HttpClient` of AI** — a ubiquitous abstraction registered via DI
- **Middleware is composable** — `.UseFunctionInvocation().UseOpenTelemetry()` chains like ASP.NET middleware
- **Aspire integration** handles connection strings — no hardcoded endpoints or API keys
- **`.AsIChatClient()`** bridges the OpenAI SDK to MEAI — use it when pointing at OpenAI-compatible APIs
- **Provider swap is a DI change** — business logic never references provider-specific types
- **Embeddings follow the same pattern** — `IEmbeddingGenerator` is the embedding equivalent of `IChatClient`
