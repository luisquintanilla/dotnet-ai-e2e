# Layer 7: AI Evaluation — Measuring Quality of Non-Deterministic Systems

> **If you can't measure it, you can't ship it — and LLMs are non-deterministic by nature.**

---

## The Problem: How Do You Test Something That Gives Different Answers Every Time?

Traditional software testing relies on determinism: given input X, expect output Y. But LLMs are
inherently non-deterministic. Ask the same question twice, get two different phrasings. Both might
be correct — or one might hallucinate a warranty policy that doesn't exist.

You can't write `Assert.Equal("expected response", llmResponse)`. You need a different approach.

**AI evaluation** uses a **judge LLM** to score responses on quality dimensions:

| Dimension | What it measures | Example failure |
|---|---|---|
| **Relevance** | Does the response address the question? | User asks about headphones, agent talks about speakers |
| **Groundedness** | Is the response supported by provided context? | Agent invents a "lifetime warranty" that doesn't exist |
| **Coherence** | Is the response logically structured? | Agent contradicts itself mid-response |
| **Fluency** | Is the language natural and professional? | Broken sentences, robotic phrasing |
| **Completeness** | Does the response cover all aspects? | User asks about return AND warranty, agent only covers return |
| **Retrieval** | Did the system find the right documents? | Vector search returned irrelevant chunks |

This is the approach used by `Microsoft.Extensions.AI.Evaluation` — a library that ships evaluators
for each of these dimensions and generates HTML reports you can review.

---

## The Test Structure: 6 Evaluators, 5 Scenarios

The evaluation tests live in `ContosoSupport.Evaluation/WorkflowEvaluationTests.cs`. Here's how
the evaluators and judge LLM are configured:

```csharp
public class WorkflowEvaluationTests : IAsyncDisposable
{
    private static readonly ReportingConfiguration s_reportingConfig;

    static WorkflowEvaluationTests()
    {
        // Evaluators — these are the verified available evaluators
        IEvaluator relevanceEvaluator = new RelevanceEvaluator();
        IEvaluator groundednessEvaluator = new GroundednessEvaluator();
        IEvaluator coherenceEvaluator = new CoherenceEvaluator();
        IEvaluator fluencyEvaluator = new FluencyEvaluator();
        IEvaluator completenessEvaluator = new CompletenessEvaluator();
        IEvaluator retrievalEvaluator = new RetrievalEvaluator();

        // Judge LLM for evaluation — uses Azure OpenAI
        var endpoint = Environment.GetEnvironmentVariable(
            "AZURE_OPENAI_ENDPOINT") ?? "https://your-openai.openai.azure.com/";
        var apiKey = Environment.GetEnvironmentVariable(
            "AZURE_OPENAI_API_KEY") ?? "your-api-key";

        var openAiClient = new OpenAIClient(
            new ApiKeyCredential(apiKey),
            new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
        IChatClient judgeChatClient = openAiClient
            .GetChatClient("gpt-4.1").AsIChatClient();

        var chatConfig = new ChatConfiguration(judgeChatClient);

        s_reportingConfig = DiskBasedReportingConfiguration.Create(
            storageRootPath: Path.Combine(
                AppContext.BaseDirectory, "eval-results"),
            evaluators: [relevanceEvaluator, groundednessEvaluator,
                         coherenceEvaluator, fluencyEvaluator,
                         completenessEvaluator, retrievalEvaluator],
            chatConfiguration: chatConfig,
            executionName: "v1");
    }
```

### Why these design decisions?

1. **Static configuration** — The `ReportingConfiguration` is created once in the static
   constructor. Each evaluator internally prompts the judge LLM, so reusing a single config
   avoids repeated client instantiation.

2. **`DiskBasedReportingConfiguration`** — Results are stored on disk in `eval-results/`. This
   enables response caching (the same prompt+response pair won't be re-evaluated) and persistent
   report generation.

3. **`executionName: "v1"`** — Tags this evaluation run. When you change prompts or agent logic,
   bump this to `"v2"` to compare results across versions.

4. **GPT-4.1 as judge** — The judge model should be at least as capable as the model being
   evaluated. Using GPT-4.1 to judge GPT-4.1 responses is standard practice.

---

## The 5 Test Scenarios

Each test follows the same pattern: create a scenario run, send a message, evaluate the response.

### Scenario 1: Product Inquiry

```csharp
[Fact]
public async Task ProductInquiry_ShouldReturnRelevantInfo()
{
    await using ScenarioRun scenarioRun =
        await s_reportingConfig.CreateScenarioRunAsync(
            scenarioName: "ProductInquiry");

    IChatClient chatClient =
        scenarioRun.ChatConfiguration!.ChatClient;

    var messages = new List<ChatMessage>
    {
        new(ChatRole.User, "Tell me about the X500 headphones")
    };
    ChatResponse response =
        await chatClient.GetResponseAsync(messages);

    EvaluationResult result = await scenarioRun.EvaluateAsync(
        messages,
        response,
        additionalContext: [new GroundednessEvaluatorContext(
            "The X500 headphones feature Active Noise Cancellation, " +
            "30hr battery life, Bluetooth 5.3, foldable design, " +
            "40mm drivers, priced at $199 with a 90-day warranty.")]);

    Assert.False(result.ContainsDiagnostics(
        d => d.Severity >= EvaluationDiagnosticSeverity.Warning));
}
```

**What's being tested**: Can the agent accurately describe a product using its knowledge base?

**Groundedness context**: The evaluator is given the *actual facts* about the X500. If the agent
says "50-hour battery life" when the truth is 30 hours, the groundedness score drops.

### Scenario 2: Warranty Claim

```csharp
[Fact]
public async Task WarrantyClaim_ShouldResolveCorrectly()
{
    await using ScenarioRun scenarioRun =
        await s_reportingConfig.CreateScenarioRunAsync(
            scenarioName: "WarrantyClaim");

    var messages = new List<ChatMessage>
    {
        new(ChatRole.User,
            "My headphones broke, I bought them 2 months ago, " +
            "order ORD-2025-1001")
    };
    ChatResponse response = await scenarioRun
        .ChatConfiguration!.ChatClient.GetResponseAsync(messages);

    EvaluationResult result = await scenarioRun.EvaluateAsync(
        messages, response,
        additionalContext: [new GroundednessEvaluatorContext(
            "Order ORD-2025-1001 is for X500 headphones purchased " +
            "2025-12-15 by Jane Doe (premium member). X500 warranty " +
            "is 90 days + 90 days premium bonus = 180 days total. " +
            "Warranty is active.")]);

    Assert.False(result.ContainsDiagnostics(
        d => d.Severity >= EvaluationDiagnosticSeverity.Warning));
}
```

**What's being tested**: Does the agent correctly identify the warranty status and take action?

### Scenario 3: Frustrated Customer

```csharp
[Fact]
public async Task FrustratedCustomer_ShouldBeEmpathetic()
{
    var messages = new List<ChatMessage>
    {
        new(ChatRole.User,
            "This is the THIRD time I'm calling about this garbage " +
            "product!!! My X500 headphones keep disconnecting and " +
            "nobody has helped me!")
    };
    // ... evaluate with troubleshooting context
}
```

**What's being tested**: Does the agent respond with empathy when sentiment is NEGATIVE? The
sentiment analysis pipeline feeds into the response agent's instructions — this scenario verifies
that the entire chain (sentiment detection → empathetic response) works correctly.

### Scenario 4: Policy Question

Tests factual accuracy on return policy details (30-day window, 15% restocking fee, etc.).

### Scenario 5: Ambiguous Request

```csharp
[Fact]
public async Task AmbiguousRequest_ShouldClarifyAndRetrieve()
{
    var messages = new List<ChatMessage>
    {
        new(ChatRole.User, "My order isn't working")
    };
    ChatResponse response = await scenarioRun
        .ChatConfiguration!.ChatClient.GetResponseAsync(messages);

    // No groundedness context — evaluates on coherence/relevance only
    EvaluationResult result =
        await scenarioRun.EvaluateAsync(messages, response);
}
```

**What's being tested**: When the user's request is vague, does the agent ask clarifying questions
rather than guessing? Note there's no `GroundednessEvaluatorContext` here — the evaluation focuses
on whether the response is coherent and relevant even without specific ground truth.

---

## The Assertion Pattern

Every test ends with:

```csharp
Assert.False(
    result.ContainsDiagnostics(
        d => d.Severity >= EvaluationDiagnosticSeverity.Warning));
```

This checks that **no evaluator flagged a warning or error**. Each evaluator scores the response
on a scale (typically 1–5) and emits diagnostics if the score falls below a threshold. A warning
means the response has quality issues; an error means it's unacceptable.

This is a **quality gate**: the test passes only if all six evaluators are satisfied.

---

## Running Evaluations and Generating Reports

```bash
# Run the evaluation tests
dotnet test ContosoSupport.Evaluation

# Generate an HTML report from cached results
dotnet aieval report eval-results/
```

### Response Caching

The `DiskBasedReportingConfiguration` caches responses on disk. This means:

- **First run**: Each scenario calls the LLM, stores the response, then evaluates it.
- **Subsequent runs**: If the prompt hasn't changed, the cached response is re-evaluated without
  making another LLM call.

This dramatically reduces cost when iterating on evaluators or adding new quality dimensions.
You change an evaluator, re-run, and only the evaluation (not the generation) uses LLM tokens.

### Report Output

The `dotnet aieval report` command generates an HTML dashboard showing:

- Per-scenario scores across all 6 dimensions
- Score trends across execution versions (`v1`, `v2`, etc.)
- Individual evaluator breakdowns with the judge's reasoning
- Pass/fail status for the quality gate

---

## Why Evaluation Matters for Production

Evaluation isn't just for development. It's part of the deployment pipeline:

```
Code change → Build → Unit tests → AI evaluation → Deploy
                                        ↓
                                  Quality gate:
                                  All 6 dimensions ≥ threshold?
                                        ↓
                                  Yes → Deploy
                                  No  → Block + investigate
```

Without evaluation, you're shipping prompt changes blind. A small wording change in the system
prompt could cause the agent to stop acknowledging frustrated customers, or to hallucinate
warranty policies. The evaluation suite catches these regressions before users do.

---

## Key Concepts

- **Judge LLM pattern** — Use a capable LLM (GPT-4.1) to evaluate responses from your system on
  quality dimensions like relevance, groundedness, and coherence.
- **6 evaluators** — Relevance, Groundedness, Coherence, Fluency, Completeness, and Retrieval
  cover different aspects of response quality.
- **Groundedness context** — Provide the evaluator with ground truth facts so it can detect
  hallucinations (e.g., agent claims "lifetime warranty" when it's actually 90 days).
- **Response caching** — `DiskBasedReportingConfiguration` caches LLM responses so you can
  re-evaluate without re-generating, saving cost and time.
- **Quality gate** — `Assert.False(result.ContainsDiagnostics(...))` fails the test if any
  evaluator flags a warning, preventing quality regressions from shipping.
- **Version tracking** — The `executionName` parameter lets you compare evaluation results across
  prompt or agent logic changes.
