using DocAI.Llm;

namespace DocAI.Evals;

/// <summary>
/// Offline-lane chat client for showcase scenarios. Routes CompleteAsync by prompt shape:
/// system prompt containing "report consolidator" → canned report markdown; otherwise step output.
/// </summary>
public sealed class ScenarioChatClient : IChatClient
{
    const string ConsolidatorMarker = "report consolidator";

    string stepReply = "";
    string consolidatorReply = "";

    public void BeginScenario(string step, string consolidator)
    {
        stepReply = step;
        consolidatorReply = consolidator;
    }

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default) =>
        CompleteAsync(messages, tools: null, jsonMode: false, cancellationToken);

    public Task<ChatCompletion> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        bool jsonMode,
        CancellationToken cancellationToken = default)
    {
        var content = messages.Any(message => message.Content.Contains(ConsolidatorMarker, StringComparison.OrdinalIgnoreCase))
            ? consolidatorReply
            : stepReply;
        return Task.FromResult(new ChatCompletion(content));
    }

    public async IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }

    public async IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }
}
