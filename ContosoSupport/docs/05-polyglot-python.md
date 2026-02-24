# Layer 5: Python + Polyglot Architecture

> **Use the right tool for the job — not every AI task needs an LLM.**

---

## The Problem: Not Everything Should Be an LLM Call

When a customer writes _"This is the THIRD time I'm calling about this garbage product!!!"_, you don't
need GPT-4 to tell you they're upset. Sentiment analysis is a **solved ML problem** — one that
dedicated models handle faster, cheaper, and more deterministically than a general-purpose LLM.

| Approach | Latency | Cost per call | Deterministic? |
|---|---|---|---|
| GPT-4 prompt: "Rate sentiment 1-5" | ~800ms | ~$0.003 | ❌ No |
| HuggingFace `distilbert-base` | ~15ms | $0.00 (local) | ✅ Yes |

**Why this matters:**
- **Cost**: Sentiment runs on every single message. At scale, LLM calls add up fast.
- **Determinism**: The same input always produces the same output — critical for testing and evaluation.
- **Speed**: A fine-tuned classifier is 50x faster than a round-trip to Azure OpenAI.
- **Separation of concerns**: Sentiment is a classification task, not a generation task.

This is the polyglot principle: **use Python's ML ecosystem where it excels**, and .NET where
*it* excels (orchestration, type safety, enterprise integration).

---

## The Python Service: HuggingFace + FastAPI

The sentiment service lives in `ContosoSupport/PythonSentiment/src/main.py` — a standalone FastAPI application
that loads a HuggingFace transformer model at startup and exposes a single `/analyze` endpoint.

```python
"""Sentiment analysis service using HuggingFace transformers."""

import logging
from contextlib import asynccontextmanager

from fastapi import FastAPI
from pydantic import BaseModel
from transformers import pipeline

logger = logging.getLogger(__name__)

sentiment_pipeline = None

@asynccontextmanager
async def lifespan(app: FastAPI):
    global sentiment_pipeline
    logger.info("Loading sentiment analysis model...")
    sentiment_pipeline = pipeline("sentiment-analysis")
    logger.info("Model loaded successfully.")
    yield
    logger.info("Shutting down sentiment service.")

app = FastAPI(title="Contoso Sentiment Analyzer", lifespan=lifespan)

class AnalyzeRequest(BaseModel):
    text: str

class AnalyzeResponse(BaseModel):
    label: str  # "POSITIVE" or "NEGATIVE"
    score: float  # confidence 0.0-1.0

@app.post("/analyze", response_model=AnalyzeResponse)
async def analyze(request: AnalyzeRequest):
    result = sentiment_pipeline(request.text)
    return AnalyzeResponse(
        label=result[0]["label"],
        score=result[0]["score"],
    )

@app.get("/health")
async def health():
    return {"status": "healthy", "model_loaded": sentiment_pipeline is not None}
```

### Design decisions in this service

1. **Lifespan context manager** — The model loads once at startup, not per-request. The
   `distilbert-base-uncased-finetuned-sst-2-english` model (~260MB) takes ~2 seconds to load but
   then runs inference in milliseconds.

2. **Pydantic models** — `AnalyzeRequest` and `AnalyzeResponse` provide automatic validation and
   OpenAPI schema generation. The C# side knows exactly what to send and expect.

3. **Health endpoint** — Aspire uses `/health` to determine when the service is ready. The
   `model_loaded` field lets you distinguish between "app is running" and "model is ready."

4. **`pipeline("sentiment-analysis")`** — This is HuggingFace's high-level API. Under the hood it
   loads `distilbert-base-uncased-finetuned-sst-2-english`, a model fine-tuned on the Stanford
   Sentiment Treebank. No configuration needed — it just works.

---

## The Bridge: SentimentProxyAgent (C# → HTTP → Python)

The Python service doesn't know it's part of a multi-agent workflow. It just receives text and
returns a label. The **SentimentProxyAgent** bridges the gap — it implements the `AIAgent` base
class from Microsoft.Agents so it can participate in the agent workflow, while internally just
making an HTTP call to the Python service.

```csharp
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

### Why a proxy agent instead of a direct HTTP call?

The workflow orchestrator (`AgentWorkflowBuilder`) works with `AIAgent` instances. By wrapping the
HTTP call in an `AIAgent`, the sentiment service becomes a **first-class participant** in the
concurrent workflow:

```
[Research Agent || Sentiment Proxy Agent] → Response Agent
```

The orchestrator doesn't care that one agent calls an LLM and the other calls a Python service.
They both implement the same interface, they both run concurrently, and their results both flow
to the response agent.

---

## Aspire Integration: `AddUvicornApp()` + `WithUv()`

The Python service is integrated into the Aspire AppHost just like any .NET project:

```csharp
// Python Sentiment Agent
var pythonSentiment = builder.AddUvicornApp(
    "sentiment-agent", "../PythonSentiment", "src.main:app")
    .WithUv()
    .WithEndpoint("http", endpoint => endpoint.Port = 5200);
```

And the AgentWorker references it via Aspire service discovery:

```csharp
var agentWorker = builder.AddProject<Projects.ContosoSupport_AgentWorker>(
    "agent-worker")
    .WithReference(pythonSentiment)  // ← Aspire wires the connection
    // ...
```

On the C# side, the HTTP client is configured with Aspire's service discovery URI scheme:

```csharp
builder.Services.AddHttpClient("sentiment-agent", client =>
{
    client.BaseAddress = new Uri("https+http://sentiment-agent");
});
```

The name `"sentiment-agent"` matches the Aspire resource name. The `https+http://` scheme
tells Aspire's `ServiceDiscoveryHttpMessageHandler` to resolve this to the actual
`localhost:PORT` where the Python service is running. Using a plain `http://` scheme would
bypass service discovery and attempt DNS resolution, which fails. No hardcoded URLs, no
environment variable juggling.

### What `AddUvicornApp` and `WithUv` do

- **`AddUvicornApp`** — Tells Aspire to launch a Uvicorn ASGI server pointing at the FastAPI app
  (`src.main:app` means the `app` object in `src/main.py`).
- **`WithUv`** — Uses [uv](https://github.com/astral-sh/uv), the fast Python package manager, to
  manage the virtual environment and dependencies. This means `dotnet run` handles Python
  dependency installation automatically.
- **`WithEndpoint`** — Configures the HTTP endpoint's target port so other services can discover and connect.

---

## Key Concepts

- **Polyglot architecture** — Use each language where it's strongest. Python for ML inference,
  C# for orchestration and enterprise integration.
- **Proxy agent pattern** — Wrap non-LLM services in the `AIAgent` interface so they participate
  in agent workflows transparently.
- **Aspire service discovery** — No hardcoded URLs. Services reference each other by name, and
  Aspire resolves addresses at runtime.
- **Right-sized AI** — Not every AI task needs an LLM. Sentiment analysis with a dedicated
  classifier is 50x faster, deterministic, and free.
- **`AddUvicornApp` + `WithUv`** — Aspire manages Python services alongside .NET projects,
  including dependency installation and lifecycle management.
