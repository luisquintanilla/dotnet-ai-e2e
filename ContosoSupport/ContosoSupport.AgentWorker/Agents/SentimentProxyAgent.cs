using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System.Text.Json;

namespace ContosoSupport.AgentWorker.Agents;

public class SentimentProxyAgent(HttpClient httpClient) : AIAgent
{
    public override string Name => "sentiment";
    public override string? Description => "Analyzes customer sentiment via Python HuggingFace service";

    protected override async Task<AgentResponse> RunCoreAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var userMessage = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? "";

        var response = await httpClient.PostAsJsonAsync("/analyze",
            new { text = userMessage }, cancellationToken);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<SentimentResult>(cancellationToken: cancellationToken);

        var sentimentMessage = new ChatMessage(ChatRole.Assistant,
            $"[SENTIMENT ANALYSIS] Label: {result?.Label}, Confidence: {result?.Score:F2}");

        return new AgentResponse([sentimentMessage]);
    }

    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages,
        AgentSession? session = null,
        AgentRunOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var result = await RunCoreAsync(messages, session, options, cancellationToken);
        var text = result.Messages.FirstOrDefault()?.Text ?? "";
        yield return new AgentResponseUpdate(ChatRole.Assistant, text);
    }

    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default)
        => new(new SentimentSession());

    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(
        AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
        => new(JsonSerializer.SerializeToElement(new { type = "sentiment" }, jsonSerializerOptions));

    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
        JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
        => new(new SentimentSession());

    private record SentimentResult(string Label, double Score);

    private sealed class SentimentSession : AgentSession { }
}
