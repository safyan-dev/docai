using DocAI.Llm;

namespace DocAI.Evals;

/// <summary>
/// Offline-lane chat client for the showcase scenarios (T-32). Routes each
/// CompleteAsync call by its prompt shape — the same routing the real callers
/// establish deterministically:
///   - jsonMode:true                      → the scenario's canned plan reply (Planner)
///   - system prompt "report consolidator" → the scenario's canned report (ReportConsolidator)
///   - anything else                      → the scenario's canned step output (RealStepExecutor)
/// Canned replies are pre-substituted per scenario by the runner (uploaded document ids
/// and source numbers), so the offline deliverable goes through the real DeliverableBuilder
/// and CitationVerifier pipeline against the real chunked documents.
/// Not used by the delegation pipeline's streaming path (RagPipeline); StreamAsync yields nothing.
/// </summary>
public sealed class ScenarioChatClient : IChatClient
{
    const string ConsolidatorMarker = "report consolidator";

    string planReply = "";
    string stepReply = "";
    string consolidatorReply = "";

    public void BeginScenario(string plan, string step, string consolidator)
    {
        planReply = plan;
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
        var content = jsonMode
            ? planReply
            : messages.Any(message => message.Content.Contains(ConsolidatorMarker, StringComparison.OrdinalIgnoreCase))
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
