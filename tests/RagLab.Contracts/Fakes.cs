using System.Runtime.CompilerServices;
using RagLab.Llm;

namespace RagLab.Contracts;

/// <summary>
/// Deterministic chat client fake: streams a scripted reply one word at a time,
/// records the last request, and reports fixed usage. Configure <see cref="Reply"/>
/// (or <see cref="StreamChunks"/> for raw chunk control) per test.
/// </summary>
public sealed class FakeChatClient : IChatClient
{
    public string Reply { get; set; } = "fake answer";

    /// <summary>Raw streaming chunks to emit instead of word-splitting <see cref="Reply"/>. When set, Usage is taken from <see cref="StreamUsage"/>.</summary>
    public IReadOnlyList<ChatStreamChunk>? StreamChunks { get; set; }

    public ChatUsage? StreamUsage { get; set; } = new(10, 5, 15);

    /// <summary>When set, streaming throws this instead of yielding chunks.</summary>
    public Exception? StreamError { get; set; }

    public IReadOnlyList<ChatMessage> LastStreamRequest { get; private set; } = [];

    public IReadOnlyList<ChatTool>? LastTools { get; private set; }

    public bool LastJsonMode { get; private set; }

    /// <summary>Tool calls surfaced by the fake's non-streaming completion. Default null.</summary>
    public IReadOnlyList<ChatToolCall>? CompleteToolCalls { get; set; }

    private int _streamCallCount;

    public int StreamCallCount => _streamCallCount;

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        => CompleteAsync(messages, null, jsonMode: false, cancellationToken);

    public Task<ChatCompletion> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        bool jsonMode,
        CancellationToken cancellationToken = default)
    {
        LastStreamRequest = messages;
        LastTools = tools;
        LastJsonMode = jsonMode;
        return Task.FromResult(new ChatCompletion(Reply, CompleteToolCalls));
    }

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        CancellationToken cancellationToken = default)
        => StreamAsync(messages, null, cancellationToken);

    public async IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _streamCallCount);
        LastStreamRequest = messages;

        if (StreamError is not null)
            throw StreamError;

        if (StreamChunks is not null)
        {
            foreach (var chunk in StreamChunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return chunk;
            }

            yield break;
        }

        foreach (var word in Reply.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new ChatStreamChunk(word + " ", null);
        }

        if (StreamUsage is not null)
            yield return new ChatStreamChunk(null, StreamUsage);
    }
}

/// <summary>
/// Deterministic embedding fake. <see cref="Vectors"/> maps an input text to its
/// embedding; unknown texts fall back to <see cref="DefaultVector"/>. Vectors are
/// copied on return so callers can mutate their result safely.
/// </summary>
public sealed class FakeEmbeddingClient : IEmbeddingClient
{
    public Dictionary<string, float[]> Vectors { get; } = new();

    public float[] DefaultVector { get; set; } = [1f, 0f, 0f];

    public int EmbedCallCount;

    public Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        EmbedCallCount++;
        var result = new float[texts.Count][];
        for (var i = 0; i < texts.Count; i++)
            result[i] = Vectors.TryGetValue(texts[i], out var v) ? [.. v] : [.. DefaultVector];
        return Task.FromResult<float[][]>(result);
    }
}
