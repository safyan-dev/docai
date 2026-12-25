using System.Runtime.CompilerServices;

namespace DocAI.Llm;

/// <summary>Development-only fakes when <see cref="Configuration.LlmOptions.UseTestFakes"/> is true (E2E host).</summary>
public sealed class DevFakeChatClient : IChatClient
{
    public string Reply { get; init; } =
        """
        # Report

        The refund window is thirty days from purchase.

        ## References

        [1] sample-faq.md
        """;

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        => CompleteAsync(messages, null, jsonMode: false, cancellationToken);

    public Task<ChatCompletion> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        bool jsonMode,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new ChatCompletion(Reply, null));

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        => StreamAsync(messages, null, cancellationToken);

    public async IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var word in Reply.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new ChatStreamChunk(word + " ", null);
        }

        yield return new ChatStreamChunk(null, new ChatUsage(10, 5, 15));
    }
}

public sealed class DevFakeEmbeddingClient : IEmbeddingClient
{
    public float[] DefaultVector { get; init; } = [1f, 0f, 0f];

    public Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        var result = new float[texts.Count][];
        for (var i = 0; i < texts.Count; i++)
            result[i] = [.. DefaultVector];
        return Task.FromResult(result);
    }
}