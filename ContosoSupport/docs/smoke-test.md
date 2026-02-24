# Smoke Test Guide — Step by Step

> A user-friendly, copy-paste-everything manual testing guide. Each step tells you exactly what to type and exactly what to look for.

## Before You Start — Checklist

You need these things. If any is missing, stop and install it first.

| # | Requirement | How to check | Install link |
|---|---|---|---|
| 1 | .NET 10 SDK | `dotnet --version` → should say `10.x.x` | [dot.net/download](https://dotnet.microsoft.com/download/dotnet/10.0) |
| 2 | Aspire CLI | `aspire --version` → should say `13.x.x` | [aspire.dev/get-started/install-cli](https://aspire.dev/get-started/install-cli/) |
| 3 | Python 3.12+ | `python --version` → should say `3.12.x` or higher | [python.org](https://python.org) |
| 4 | uv (Python package manager) | `uv --version` → should say `0.x.x` | `pip install uv` or [docs.astral.sh/uv](https://docs.astral.sh/uv/) |
| 5 | Azure CLI | `az --version` → should show a version | [aka.ms/installazurecli](https://aka.ms/installazurecli) |
| 6 | Azure OpenAI resource | Must have `gpt-4.1` and `text-embedding-3-small` deployments | [Azure Portal](https://portal.azure.com) |

---

## Step 1 — Build the Solution

**What you type:**

```powershell
cd C:\Dev\dotnet-ai-e2e\ContosoSupport
dotnet build
```

**What you should see:**

```
Build succeeded.
    0 Error(s)
```

**If it fails:** Read the error message. Most likely a missing SDK or package restore issue. Try `dotnet restore` first.

---

## Step 2 — Configure Azure OpenAI Credentials

**What you type:**

```powershell
cd C:\Dev\dotnet-ai-e2e\ContosoSupport\ContosoSupport.AppHost

# First, log into Azure (opens a browser)
az login

# Then set the connection string (replace YOUR-ACCOUNT with your Azure OpenAI resource name)
dotnet user-secrets set "ConnectionStrings:openai" "https://YOUR-ACCOUNT.openai.azure.com/"
```

**What you should see:**

```
Successfully saved secret = ConnectionStrings:openai to the secret store.
```

**How to find YOUR-ACCOUNT:**
1. Go to [Azure Portal](https://portal.azure.com)
2. Find your Azure OpenAI resource
3. Go to "Keys and Endpoint"
4. Copy the "Endpoint" URL — it looks like `https://my-openai-resource.openai.azure.com/`
5. Replace `YOUR-ACCOUNT` with `my-openai-resource`

**If using API key instead** (no managed identity):
```powershell
dotnet user-secrets set "ConnectionStrings:openai" "Endpoint=https://YOUR-ACCOUNT.openai.azure.com/;Key=YOUR-KEY-HERE"
```

---

## Step 3 — Verify Your Credentials

**What you type:**

```powershell
dotnet user-secrets list
```

**What you should see:**

```
ConnectionStrings:openai = https://your-account.openai.azure.com/
```

If it's blank or shows an error, go back to Step 2.

---

## Step 4 — Launch Everything with Aspire

**What you type (pick one):**

**Option A — Aspire CLI** (if you have `aspire` installed):
```powershell
cd C:\Dev\dotnet-ai-e2e\ContosoSupport
aspire run
```

**Option B — dotnet CLI** (works without Aspire CLI):
```powershell
cd C:\Dev\dotnet-ai-e2e\ContosoSupport
dotnet run --project ContosoSupport.AppHost
```

**What you should see (approximately):**

```
info: Aspire.Hosting.DistributedApplication[0]
      Aspire version: 13.3.0
info: Aspire.Hosting.DistributedApplication[0]
      Distributed application starting.
info: Aspire.Hosting.DistributedApplication[0]
      Now listening on: https://localhost:17225
info: Aspire.Hosting.DistributedApplication[0]
      Login to the dashboard at https://localhost:17225/login?t=<token>
```

**Important:** Copy that dashboard URL (the one with `/login?t=...`). Open it in your browser.

**If it fails with a credentials error:** Double-check Step 2. Make sure `az login` succeeded and your account has the "Cognitive Services OpenAI User" role on the Azure OpenAI resource.

---

## Step 5 — Check the Aspire Dashboard

Open the Dashboard URL from Step 4 in your browser.

**What you should see:**

A table of resources with these services:

| Resource | Type | Status you want |
|----------|------|-----------------|
| `ingestion` | Project | Running ✅ |
| `mcp-server` | Project | Running ✅ |
| `agent-worker` | Project | Running ✅ |
| `web` | Project | Running ✅ |
| `sentiment-agent` | Uvicorn | Running ✅ |

**What to do if a service is red/failed:**
1. Click on the service name
2. Click "Logs" tab
3. Read the error — it usually tells you exactly what's wrong

**Common issues:**
- `sentiment-agent` fails → Python or uv not installed, or dependencies not downloaded yet (give it 30-60 seconds on first run — it downloads PyTorch)
- `ingestion` fails → Azure OpenAI credentials wrong
- `agent-worker` won't start → It waits for `ingestion` to finish first (by design)

---

## Step 6 — Verify Data Ingestion

In the Aspire Dashboard, click on `ingestion` → **Logs** tab.

**What you should see (after 10-30 seconds):**

```
info: ContosoSupport.Ingestion.IngestionWorker
      Starting ingestion from ...\ContosoSupport.Ingestion\bin\Debug\net10.0\data...
info: ContosoSupport.Ingestion.IngestionWorker
      Ingested 'products\contoso-x500-headphones.md': True
info: ContosoSupport.Ingestion.IngestionWorker
      Ingested 'products\contoso-s200-speaker.md': True
      ... (15 files total)
info: ContosoSupport.Ingestion.IngestionWorker
      Ingestion completed successfully.
```

**If you see 15 "Ingested ... True" lines**, ingestion is working. ✅

**If it's stuck or erroring:** Check that the `data/` directory has 15 `.md` files:
```powershell
Get-ChildItem ContosoSupport\ContosoSupport.Ingestion\data -Recurse -Filter *.md | Measure-Object
# Should say Count: 15
```

---

## Step 7 — Verify the MCP Server

In the Aspire Dashboard, find `mcp-server` and copy its HTTP endpoint URL (e.g., `http://localhost:5xxx`).

**What you type (in a new terminal):**

```powershell
# Health check
Invoke-RestMethod -Uri "http://localhost:<PORT>/health"
```

Replace `<PORT>` with the actual port from the dashboard.

**What you should see:**

```
Healthy
```

---

## Step 8 — Verify Python Sentiment Service

In the Aspire Dashboard, find `sentiment-agent` and note its HTTP endpoint.

**What you type (in a new terminal):**

```powershell
# Health check
Invoke-RestMethod -Uri "http://localhost:<PORT>/health"
```

**What you should see:**

```
status       model_loaded
------       ------------
healthy      True
```

**Now test sentiment analysis:**

```powershell
$body = @{ text = "I love these headphones!" } | ConvertTo-Json
Invoke-RestMethod -Uri "http://localhost:<PORT>/analyze" -Method Post -Body $body -ContentType "application/json"
```

**What you should see:**

```
label     score
-----     -----
POSITIVE  0.9998  (or similar high score)
```

**Test negative sentiment:**

```powershell
$body = @{ text = "This product is terrible garbage!" } | ConvertTo-Json
Invoke-RestMethod -Uri "http://localhost:<PORT>/analyze" -Method Post -Body $body -ContentType "application/json"
```

**What you should see:**

```
label     score
-----     -----
NEGATIVE  0.9997  (or similar high score)
```

If both return correct labels, the Python sentiment service is working. ✅

---

## Step 9 — Open the Chat UI

In the Aspire Dashboard, find `web` and click on its HTTPS endpoint URL. It opens in your browser.

**What you should see:**

A chat page with:
- Header: "🎧 Contoso Electronics Support"
- Three suggestion buttons
- A text input at the bottom

---

## Step 10 — Test Scenario 1: Product Information

**What you type in the chat:**

```
Tell me about the X500 headphones
```

**What you should see (within 5-10 seconds):**

An assistant response that mentions several of these:
- ✅ Active Noise Cancellation
- ✅ 30-hour battery life
- ✅ Bluetooth 5.3
- ✅ $199 price
- ✅ 90-day warranty

**What this tests:** Research Agent → vector search → finds product docs → LLM summarizes

**If the response is generic or says "I don't know":** Ingestion may not have completed. Go back to Step 6.

---

## Step 11 — Test Scenario 2: Order Lookup + Warranty Check

**What you type in the chat:**

```
Can you check the warranty on my order ORD-2025-1001?
```

**What you should see:**

An assistant response that mentions:
- ✅ The order is for **X500 Headphones**
- ✅ Purchased on **2025-12-15**
- ✅ Customer is **Jane Doe** (premium member)
- ✅ Warranty status (90 days base + 90 days premium = 180 days)
- ✅ Whether warranty is ACTIVE or EXPIRED (depends on today's date)

**What this tests:** Response Agent → MCP tools → `check_warranty` → warranty calculation with premium bonus

---

## Step 12 — Test Scenario 3: Frustrated Customer (Sentiment Detection)

**What you type in the chat:**

```
This is the THIRD time I'm calling about this garbage! My X500 headphones keep disconnecting and nobody has helped me! I want a replacement NOW!
```

**What you should see:**

An assistant response that is:
- ✅ **Empathetic** — acknowledges frustration ("I'm sorry", "I understand your frustration")
- ✅ **Action-oriented** — offers to check warranty and initiate replacement
- ✅ **Includes troubleshooting** — factory reset steps, Bluetooth re-pairing
- ✅ **NOT dismissive** — doesn't say "calm down" or ignore the frustration

**What this tests:**
1. Sentiment Agent detects NEGATIVE sentiment (via Python)
2. Research Agent finds troubleshooting docs (via vector search)
3. Response Agent adapts tone based on sentiment + takes action via MCP tools

---

## Step 13 — Check Distributed Traces

Go back to the Aspire Dashboard. Click **Traces** in the left sidebar.

**What you should see:**

Trace entries for your recent chat messages. Click on one to expand it.

**What you're looking for in a trace:**

```
web (HTTP POST)
  └── agent-worker (HTTP POST /v1/chat/completions)
        ├── research agent
        │     └── Azure OpenAI (chat completion + function call)
        │           └── Azure OpenAI (embedding for vector search)
        ├── sentiment-agent (HTTP POST /analyze)  ← runs concurrently with research
        └── response agent
              └── Azure OpenAI (chat completion + function calls)
                    ├── MCP: check_warranty
                    └── MCP: initiate_replacement
```

If you see this nested trace structure, the full pipeline is working end-to-end. ✅

---

## Step 14 — Verify Hot Reload (Optional)

Test that the ingestion worker picks up changes automatically.

**What you type (in a new terminal):**

```powershell
# Add a new product document
@"
# Contoso Z900 Noise Machine

## Overview
The Z900 is a white noise machine for better sleep. Price: $79. Warranty: 6 months.

## Features
- 20 nature sounds
- Timer: 30/60/90 minutes
- USB-C powered
"@ | Set-Content ContosoSupport\ContosoSupport.Ingestion\data\products\contoso-z900-noise-machine.md
```

**Wait 10 seconds**, then check the `ingestion` logs in the Aspire Dashboard.

**What you should see:**

```
info: ContosoSupport.Ingestion.IngestionWorker
      File changes detected, re-running ingestion...
info: ContosoSupport.Ingestion.IngestionWorker
      Ingested 'products\contoso-z900-noise-machine.md': True
```

**Now ask in the chat:**

```
What is the Z900?
```

**What you should see:** A response mentioning "white noise machine", "$79", "6 months warranty".

**Cleanup** (remove the test file):
```powershell
Remove-Item ContosoSupport\ContosoSupport.Ingestion\data\products\contoso-z900-noise-machine.md
```

---

## Step 15 — Stop Everything

Go back to the terminal where `aspire run` or `dotnet run --project ContosoSupport.AppHost` is running.

**What you type:**

```
Ctrl+C
```

All services shut down cleanly.

---

## Troubleshooting Quick Reference

| Symptom | Likely Cause | Fix |
|---------|-------------|-----|
| `401 Unauthorized` in ingestion/agent-worker logs | Azure OpenAI credentials wrong | Redo Step 2 |
| `sentiment-agent` stays "Starting" for a long time | First-run PyTorch download (~500MB) | Wait 2-5 minutes |
| Chat returns "Sorry, an error occurred" | AgentWorker can't reach a dependency | Check all services are green in Dashboard |
| Chat response doesn't mention product details | Ingestion didn't complete | Check Step 6 |
| No traces in Dashboard | OpenTelemetry not configured | ServiceDefaults should handle this — check for build errors |
| `VECTOR_DB_PATH` error | Path issue | Check Aspire Dashboard environment vars for ingestion and agent-worker |
| Python venv errors | Wrong Python version or uv issue | `uv sync` in `ContosoSupport/PythonSentiment/` directory |

---

## Success Criteria

If you completed all steps and saw the expected output, you've verified:

- [x] **Build** — Solution compiles with 0 errors
- [x] **Credentials** — Azure OpenAI connection works
- [x] **Aspire** — All 6 services start and show green
- [x] **Ingestion** — 15 documents chunked and stored in vector DB
- [x] **MCP Server** — Health check passes
- [x] **Python Sentiment** — POSITIVE/NEGATIVE labels correct
- [x] **Chat UI** — Loads and renders
- [x] **Product Query** — Research agent finds relevant docs
- [x] **Order/Warranty** — MCP tools called correctly
- [x] **Sentiment Handling** — Empathetic response for frustrated customer
- [x] **Distributed Tracing** — Full trace visible in Dashboard
- [x] **Hot Reload** — New documents automatically ingested

🎉 **The system is fully operational.**
