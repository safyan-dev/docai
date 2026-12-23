using System.Text.Json;
using System.Text.Json.Serialization;

namespace DocAI.Evals;

/// <summary>One expected source chunk of the golden document: by doc chunk index and/or by text keywords.</summary>
public sealed record GoldenChunkRef(string? Doc, int? ChunkIndex, string[] Keywords);

/// <summary>A golden-set case: a question, what a good answer contains, and where retrieval should hit.</summary>
public sealed record GoldenCase(
    string Id,
    string Question,
    string Type,
    string[] ExpectedAnswerContains,
    GoldenChunkRef[] ExpectedSourceChunks)
{
    public bool IsNoAnswer => Type == "no-answer";
}

/// <summary>The golden set: questions over one document, plus an optional refusal-keyword override.</summary>
public sealed record GoldenSet(string Name, string DocFile, string[] RefusalKeywords, GoldenCase[] Cases);

public sealed record CheckResult(bool Pass, string? Detail = null)
{
    public static CheckResult Ok() => new(true);
    public static CheckResult Fail(string detail) => new(false, detail);
}

/// <summary>One SSE transcript observation per case: top score of the trace's first source.</summary>
public sealed record RetrievalOutcome(bool IsNoAnswer, int BestRank, double TopScore);

public sealed record RetrievalMetrics(
    double HitAt4,
    double Mrr,
    double FalseRetrievalRate,
    int AnswerableCases,
    int NoAnswerCases);

public sealed record BaselineThresholds(
    double HitAt4Min,
    double MrrMin,
    double FalseRetrievalMax,
    double PostConditionPassMin);

public sealed record StoredBaseline(
    double HitAt4,
    double Mrr,
    double FalseRetrievalRate,
    double PostConditionPassRate,
    string? WrittenAt = null);

/// <summary>Parsed result of one /api/chat SSE response.</summary>
public sealed record ChatTranscript(
    IReadOnlyList<DocAI.Rag.TraceEvent> Traces,
    string Answer,
    DocAI.Rag.DoneEvent? Done,
    IReadOnlyList<string> Errors);

public static class EvalDefaults
{
    public static readonly string[] RefusalKeywords = ["not found in", "cannot find", "no information"];

    public static readonly BaselineThresholds Thresholds = new(
        HitAt4Min: 0.9,
        MrrMin: 0.8,
        FalseRetrievalMax: 0.2,
        PostConditionPassMin: 1.0);

    /// <summary>Retrieval depth used for hit@k / MRR (matches IVectorSearch.Search's default k).</summary>
    public const int RetrievalK = 4;

    /// <summary>Top-source score above which a no-answer question counts as false retrieval.</summary>
    public const double FalseRetrievalScoreThreshold = 0.75;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
