# Contoso Electronics AI Support

AI-powered customer support demo showcasing the full .NET AI stack: **MEAI**, **MAF**, **MCP**, **Aspire**, **Data Ingestion**, **Vector Data**, **Python polyglot agents**, and **AI Evaluation**.

## Architecture

```
ContosoSupport.AppHost (Aspire Orchestration)
├── Azure OpenAI (gpt-4.1 + text-embedding-3-small)
├── ContosoSupport.Ingestion (Worker Service — ingests data/ on startup)
│   └── SQLite vector store + embedded mock documents
├── ContosoSupport.AgentWorker (MAF multi-agent workflow)
│   ├── Research Agent (LLM + vector search)
│   ├── Sentiment Proxy Agent (→ Python)
│   └── Response Agent (LLM + MCP tools)
├── PythonSentiment (FastAPI — HuggingFace sentiment analysis)
├── ContosoSupport.McpServer (MCP — order/warranty tools)
├── ContosoSupport.Web (Blazor chat UI)
└── Aspire Dashboard (traces, logs, metrics)
```

**Workflow**: Research ‖ Sentiment (concurrent) → Response (sequential)

## Prerequisites

- [.NET 10 SDK](https://dot.net/download)
- [Aspire CLI](https://aspire.dev/get-started/install-cli/) (optional but recommended)
- [Python 3.12+](https://python.org) with [uv](https://docs.astral.sh/uv/)
- Azure OpenAI deployment with `gpt-4.1` and `text-embedding-3-small` models

## Quick Start

```bash
# With Aspire CLI (recommended)
aspire run

# Or with dotnet CLI
dotnet run --project ContosoSupport.AppHost
```

Open the Aspire Dashboard URL shown in the console to see all services, traces, and logs.

## Run Evaluations

```bash
# Run evaluation test suite
dotnet test ContosoSupport/ContosoSupport.Evaluation

# Generate HTML report
dotnet aieval report
```

## Project Structure

| Project | Purpose |
|---------|---------|
| `ContosoSupport.AppHost` | Aspire orchestration — one command launches everything |
| `ContosoSupport.ServiceDefaults` | Shared OpenTelemetry, service discovery, health checks |
| `ContosoSupport.Shared` | Shared models (IngestedChunk) |
| `ContosoSupport.Ingestion` | Data ingestion worker — markdown → vector store |
| `ContosoSupport.AgentWorker` | MAF agents + workflow — the AI brain |
| `ContosoSupport.McpServer` | MCP server — order lookup, warranty check |
| `ContosoSupport.Web` | Blazor chat frontend |
| `PythonSentiment` | Python HuggingFace sentiment analysis |
| `ContosoSupport.Evaluation` | AI quality evaluation (xUnit + evaluator libraries) |

## Documentation

See [`docs/`](docs/) for an in-depth walkthrough of every layer:

1. **Foundation** — Microsoft.Extensions.AI (IChatClient abstraction)
2. **Knowledge** — Data Ingestion + Vector Data
3. **Integration** — Model Context Protocol (MCP)
4. **Intelligence** — Microsoft Agent Framework (MAF)
5. **Polyglot** — Python sentiment analysis
6. **Orchestration** — .NET Aspire
7. **Quality** — AI Evaluation
8. **Request Flow** — End-to-end trace through the system
