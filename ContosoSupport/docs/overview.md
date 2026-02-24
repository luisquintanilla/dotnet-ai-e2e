# Contoso Electronics AI Support — Architecture Overview

> A multi-service AI support system demonstrating how Microsoft's .NET AI stack — MEAI, MAF, MCP, Data Ingestion, Vector Data, Evaluation, and Aspire — fits together to power intelligent customer interactions.

## The Problem

Contoso Electronics sells headphones, watches, speakers, and smart home devices. Their support team
faces thousands of daily inquiries spanning product troubleshooting, order status, warranty claims,
and return policies. A traditional chatbot can answer FAQs, but it can't:

- **Search** product documentation to answer technical questions it wasn't pre-trained on
- **Detect** when a customer is frustrated and adapt its tone accordingly
- **Look up** live order status, warranty calculations, and replacement eligibility
- **Act** by initiating warranty replacements or providing tracking numbers
- **Improve** by measuring answer quality with automated evaluators

This demo shows how to build a system that does all of the above.

## Architecture Diagram

```
┌─────────────────────────────────────────────────────────────────────────────┐
│                        .NET Aspire AppHost                                  │
│                    (Orchestration + Service Discovery)                       │
├─────────────────────────────────────────────────────────────────────────────┤
│                                                                             │
│   ┌─────────┐        ┌──────────────────────────────┐       ┌────────────┐ │
│   │   Web   │──────▶│       AgentWorker (MAF)       │◀─────│ MCP Server │ │
│   │ Blazor  │  MEAI  │                              │ MCP   │  Orders &  │ │
│   │  Chat   │  Chat  │  ┌──────────┐ ┌───────────┐ │ Tools │ Warranties │ │
│   └─────────┘  API   │  │ Research │ │ Sentiment │ │       └────────────┘ │
│                       │  │  Agent   │ │   Proxy   │ │                      │
│                       │  │ (LLM +   │ │  Agent    │ │                      │
│                       │  │ Vector)  │ │ (HTTP)    │ │                      │
│                       │  └────┬─────┘ └─────┬─────┘ │                      │
│                       │       └──────┬──────┘       │                      │
│                       │        concurrent           │                      │
│                       │              │              │                      │
│                       │       ┌──────▼──────┐       │                      │
│                       │       │  Response   │       │                      │
│                       │       │   Agent     │       │                      │
│                       │       │ (LLM + MCP) │       │                      │
│                       │       └─────────────┘       │                      │
│                       └──────────────────────────────┘                      │
│                                    ▲                                        │
│   ┌─────────────┐                  │                    ┌────────────────┐  │
│   │  Ingestion  │──▶ SQLite Vec ◀──┘                    │   Python       │  │
│   │   Worker    │   (shared DB)                         │  Sentiment     │  │
│   │ (DataIngest)│                                       │  (HuggingFace) │  │
│   └─────────────┘                                       └────────────────┘  │
│        ▲                                                       ▲            │
│        │                                                       │            │
│   ┌────┴────┐                                        HTTP /analyze          │
│   │  /data  │                                      (Aspire discovery)       │
│   │ *.md    │                                                               │
│   └─────────┘                                                               │
├─────────────────────────────────────────────────────────────────────────────┤
│                      Azure OpenAI (gpt-4.1 + text-embedding-3-small)        │
└─────────────────────────────────────────────────────────────────────────────┘

                  ┌──────────────────────────┐
                  │  Evaluation (xUnit)      │
                  │  Relevance, Groundedness │
                  │  Coherence, Fluency,     │
                  │  Completeness, Retrieval │
                  └──────────────────────────┘
```

## Technology Stack

| Layer | Technology | NuGet / Package | Purpose |
|-------|-----------|-----------------|---------|
| Foundation | Microsoft.Extensions.AI (MEAI) | `Microsoft.Extensions.AI` | `IChatClient` and `IEmbeddingGenerator` abstractions |
| Knowledge | Data Ingestion + Vector Data | `Microsoft.Extensions.DataIngestion`, `Microsoft.Extensions.VectorData` | Markdown → chunks → embeddings → SQLite Vec |
| Integration | Model Context Protocol (MCP) | `ModelContextProtocol` | Standardized tool exposure for orders & warranties |
| Intelligence | Microsoft Agent Framework (MAF) | `Microsoft.Agents.AI` | Multi-agent workflow with concurrent + sequential steps |
| Polyglot | Python + HuggingFace | FastAPI, `transformers`, PyTorch | Sentiment analysis via cross-language HTTP |
| Orchestration | .NET Aspire | `Aspire.Hosting` | Service discovery, dependency ordering, telemetry |
| Quality | AI Evaluation | `Microsoft.Extensions.AI.Evaluation` | Automated quality scoring with LLM-as-judge |

## The Layered Model

Each layer builds on the one below it. This is intentional — it means you can adopt incrementally:

```
  ┌─────────────────────────────────────────┐
  │  7. Quality    │  Evaluation (xUnit)     │  ← "Is it working well?"
  ├────────────────┼─────────────────────────┤
  │  6. Orchestr.  │  .NET Aspire AppHost    │  ← "Wire it all together"
  ├────────────────┼─────────────────────────┤
  │  5. Polyglot   │  Python Sentiment       │  ← "Use the best tool for the job"
  ├────────────────┼─────────────────────────┤
  │  4. Intelligence│  MAF Agents + Workflow  │  ← "Coordinate specialized agents"
  ├────────────────┼─────────────────────────┤
  │  3. Integration│  MCP Server + Tools     │  ← "Let AI take actions"
  ├────────────────┼─────────────────────────┤
  │  2. Knowledge  │  Ingestion + Vector DB  │  ← "Give AI your data"
  ├────────────────┼─────────────────────────┤
  │  1. Foundation │  MEAI (IChatClient)     │  ← "Talk to any AI model"
  └────────────────┴─────────────────────────┘
```

**Layer 1 (Foundation)** — MEAI provides `IChatClient`, an abstraction over any LLM provider. Every
service in this demo uses it. Swap Azure OpenAI for Ollama by changing one line of DI registration.

**Layer 2 (Knowledge)** — The ingestion pipeline reads markdown files, splits them into semantically
coherent chunks, generates embeddings, and writes them to a SQLite vector store. The `IngestedChunk`
model uses `Vector => Text` for auto-embedding so you never manually call the embedding API.

**Layer 3 (Integration)** — The MCP server exposes order lookup, warranty checking, and replacement
initiation as discoverable tools. Any MCP-compatible client can use them — not just our agents.

**Layer 4 (Intelligence)** — MAF defines three agents (Research, Sentiment, Response) and wires them
into a concurrent→sequential workflow. Research and Sentiment run in parallel; Response synthesizes.

**Layer 5 (Polyglot)** — The Python sentiment service uses HuggingFace's pre-trained `distilbert`
model. The `SentimentProxyAgent` wraps HTTP calls in the MAF `AIAgent` interface — proving that
agents don't have to be LLM-powered.

**Layer 6 (Orchestration)** — Aspire's `AppHost` wires everything together with `.WithReference()`
and `.WaitFor()`. Service discovery means no hardcoded URLs; telemetry is automatic.

**Layer 7 (Quality)** — xUnit tests with AI evaluators score every response on relevance,
groundedness, coherence, fluency, completeness, and retrieval quality.

## How to Run

```bash
# Prerequisites: .NET 10, Aspire CLI (optional), Azure OpenAI resource, Python 3.12+

# With Aspire CLI (recommended)
aspire run

# Or with dotnet CLI
dotnet run --project ContosoSupport.AppHost
```

Aspire launches all services in dependency order:

1. **Ingestion** starts first — reads `data/**/*.md` from its embedded data directory, builds the vector store
2. **MCP Server** starts — order/warranty tools become available
3. **Python Sentiment** starts — HuggingFace model loads
4. **AgentWorker** starts after Ingestion completes — agents are ready
5. **Web** starts after AgentWorker — Blazor UI is live

Open the Aspire dashboard (shown in terminal output) to see all services, traces, and logs.

## Key Concepts

- **Every service uses MEAI** — the `IChatClient` abstraction is the common thread
- **Shared vector store** — Ingestion writes, AgentWorker reads, same SQLite file
- **MCP is a protocol, not a library** — the tools are discoverable and reusable
- **Agents are composable** — swap, add, or remove agents without changing the workflow topology
- **Evaluation is automated** — quality is measured, not guessed
- **Aspire is the glue** — service discovery, health checks, and telemetry come free
