using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.AI.Evaluation.Reporting;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;
using OpenAI;
using System.ClientModel;

namespace ContosoSupport.Evaluation;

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
        // In CI, set AZURE_OPENAI_ENDPOINT and AZURE_OPENAI_API_KEY env vars
        var endpoint = Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT")
            ?? "https://your-openai.openai.azure.com/";
        var apiKey = Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY")
            ?? "your-api-key";

        var openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey),
            new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
        IChatClient judgeChatClient = openAiClient.GetChatClient("gpt-4.1").AsIChatClient();

        var chatConfig = new ChatConfiguration(judgeChatClient);

        s_reportingConfig = DiskBasedReportingConfiguration.Create(
            storageRootPath: Path.Combine(AppContext.BaseDirectory, "eval-results"),
            evaluators: [relevanceEvaluator, groundednessEvaluator, coherenceEvaluator,
                         fluencyEvaluator, completenessEvaluator, retrievalEvaluator],
            chatConfiguration: chatConfig,
            executionName: "v1");
    }

    [Fact]
    public async Task ProductInquiry_ShouldReturnRelevantInfo()
    {
        await using ScenarioRun scenarioRun = await s_reportingConfig.CreateScenarioRunAsync(
            scenarioName: "ProductInquiry");

        IChatClient chatClient = scenarioRun.ChatConfiguration!.ChatClient;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "Tell me about the X500 headphones")
        };
        ChatResponse response = await chatClient.GetResponseAsync(messages);

        EvaluationResult result = await scenarioRun.EvaluateAsync(
            messages,
            response,
            additionalContext: [new GroundednessEvaluatorContext(
                "The X500 headphones feature Active Noise Cancellation, 30hr battery life, " +
                "Bluetooth 5.3, foldable design, 40mm drivers, priced at $199 with a 90-day warranty.")]);

        Assert.False(
            result.ContainsDiagnostics(d => d.Severity >= EvaluationDiagnosticSeverity.Warning));
    }

    [Fact]
    public async Task WarrantyClaim_ShouldResolveCorrectly()
    {
        await using ScenarioRun scenarioRun = await s_reportingConfig.CreateScenarioRunAsync(
            scenarioName: "WarrantyClaim");

        IChatClient chatClient = scenarioRun.ChatConfiguration!.ChatClient;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "My headphones broke, I bought them 2 months ago, order ORD-2025-1001")
        };
        ChatResponse response = await chatClient.GetResponseAsync(messages);

        EvaluationResult result = await scenarioRun.EvaluateAsync(
            messages,
            response,
            additionalContext: [new GroundednessEvaluatorContext(
                "Order ORD-2025-1001 is for X500 headphones purchased 2025-12-15 by Jane Doe (premium member). " +
                "X500 warranty is 90 days + 90 days premium bonus = 180 days total. Warranty is active.")]);

        Assert.False(
            result.ContainsDiagnostics(d => d.Severity >= EvaluationDiagnosticSeverity.Warning));
    }

    [Fact]
    public async Task FrustratedCustomer_ShouldBeEmpathetic()
    {
        await using ScenarioRun scenarioRun = await s_reportingConfig.CreateScenarioRunAsync(
            scenarioName: "FrustratedCustomer");

        IChatClient chatClient = scenarioRun.ChatConfiguration!.ChatClient;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "This is the THIRD time I'm calling about this garbage product!!! " +
                "My X500 headphones keep disconnecting and nobody has helped me!")
        };
        ChatResponse response = await chatClient.GetResponseAsync(messages);

        EvaluationResult result = await scenarioRun.EvaluateAsync(
            messages,
            response,
            additionalContext: [new GroundednessEvaluatorContext(
                "X500 troubleshooting: factory reset (hold power + volume down 10 seconds), " +
                "re-pair Bluetooth, check firmware update. Sentiment is NEGATIVE.")]);

        Assert.False(
            result.ContainsDiagnostics(d => d.Severity >= EvaluationDiagnosticSeverity.Warning));
    }

    [Fact]
    public async Task PolicyQuestion_ShouldReturnAccurateDetails()
    {
        await using ScenarioRun scenarioRun = await s_reportingConfig.CreateScenarioRunAsync(
            scenarioName: "PolicyQuestion");

        IChatClient chatClient = scenarioRun.ChatConfiguration!.ChatClient;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "What's your return policy?")
        };
        ChatResponse response = await chatClient.GetResponseAsync(messages);

        EvaluationResult result = await scenarioRun.EvaluateAsync(
            messages,
            response,
            additionalContext: [new GroundednessEvaluatorContext(
                "30-day return window, original packaging required, 15% restocking fee for opened items, " +
                "no fee for defective products, refund within 5-7 business days.")]);

        Assert.False(
            result.ContainsDiagnostics(d => d.Severity >= EvaluationDiagnosticSeverity.Warning));
    }

    [Fact]
    public async Task AmbiguousRequest_ShouldClarifyAndRetrieve()
    {
        await using ScenarioRun scenarioRun = await s_reportingConfig.CreateScenarioRunAsync(
            scenarioName: "AmbiguousRequest");

        IChatClient chatClient = scenarioRun.ChatConfiguration!.ChatClient;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "My order isn't working")
        };
        ChatResponse response = await chatClient.GetResponseAsync(messages);

        EvaluationResult result = await scenarioRun.EvaluateAsync(messages, response);

        Assert.False(
            result.ContainsDiagnostics(d => d.Severity >= EvaluationDiagnosticSeverity.Warning));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
