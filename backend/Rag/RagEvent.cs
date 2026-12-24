using System.Text.Json.Serialization;

namespace DocAI.Rag;

public abstract record RagEvent(string Type);

public sealed record TraceEvent(
    long RetrievalMs,
    int PromptChars,
    int ApproxTokens,
    int MemoryTurns,
    bool HasSummary,
    IReadOnlyList<SourceReference> Sources) : RagEvent("trace");

public sealed record TokenEvent(string Text) : RagEvent("token");

public sealed record DoneEvent(long? TtftMs, long TotalMs, int? PromptTokens, int? CompletionTokens) : RagEvent("done");

public sealed record ErrorEvent(string Message) : RagEvent("error");

public sealed record SourceReference
{
    public string DocId { get; init; } = "";
    public int ChunkIndex { get; init; }
    public string Doc { get; init; } = "";
    public double Score { get; init; }

    [JsonPropertyName("excerpt")]
    public string Excerpt { get; set; } = "";

    [JsonPropertyName("text")]
    public string Text
    {
        get => Excerpt;
        set => Excerpt = value;
    }

    public SourceReference() { }

    public SourceReference(string docId, int chunkIndex, string doc, double score, string excerpt)
    {
        DocId = docId;
        ChunkIndex = chunkIndex;
        Doc = doc;
        Score = score;
        Excerpt = excerpt;
    }
}