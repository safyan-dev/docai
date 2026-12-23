using DocAI.Rag;

namespace DocAI.Evals;

/// <summary>Retrieval metrics over golden cases. Pure math — no I/O.</summary>
public static class Metrics
{
    /// <summary>
    /// Best (1-based) rank among the trace sources of any expected chunk, or 0 when none match.
    /// A ref matches a source when its keywords all appear in the source text, or (when
    /// <paramref name="chunkTexts"/> is provided) when the source text equals the indexed chunk's text.
    /// Without chunk texts, a ChunkIndex ref matches the source at that 0-based trace position.
    /// </summary>
    public static int BestRank(
        IReadOnlyList<SourceReference> sources,
        IReadOnlyList<GoldenChunkRef> refs,
        IReadOnlyList<string>? chunkTexts = null)
    {
        if (refs.Count == 0) return 0;

        for (var rank = 0; rank < sources.Count; rank++)
        {
            if (Matches(sources[rank].Text, refs, rank, chunkTexts)) return rank + 1;
        }

        return 0;
    }

    static bool Matches(
        string sourceText,
        IReadOnlyList<GoldenChunkRef> refs,
        int position,
        IReadOnlyList<string>? chunkTexts)
    {
        foreach (var reference in refs)
        {
            if (reference.ChunkIndex is { } chunkIndex)
            {
                if (chunkTexts is not null
                        ? chunkIndex >= 0 && chunkIndex < chunkTexts.Count &&
                          PostConditions.Normalize(chunkTexts[chunkIndex]) == PostConditions.Normalize(sourceText)
                        : chunkIndex == position)
                    return true;
            }

            if (reference.Keywords.Length > 0 &&
                reference.Keywords.All(keyword => PostConditions.Normalize(sourceText)
                    .Contains(PostConditions.Normalize(keyword), StringComparison.Ordinal)))
                return true;
        }

        return false;
    }

    /// <summary>hit@4, MRR and no-answer false-retrieval rate. Empty inputs yield zeros.</summary>
    public static RetrievalMetrics Compute(
        IReadOnlyList<RetrievalOutcome> outcomes,
        double falseRetrievalScoreThreshold = EvalDefaults.FalseRetrievalScoreThreshold)
    {
        var answerable = outcomes.Where(outcome => !outcome.IsNoAnswer).ToList();
        var noAnswer = outcomes.Where(outcome => outcome.IsNoAnswer).ToList();

        var hit = answerable.Count == 0
            ? 0.0
            : answerable.Count(outcome => outcome.BestRank is >= 1 and <= EvalDefaults.RetrievalK)
              / (double)answerable.Count;

        var mrr = answerable.Count == 0
            ? 0.0
            : answerable.Sum(outcome =>
                  outcome.BestRank is >= 1 and <= EvalDefaults.RetrievalK ? 1.0 / outcome.BestRank : 0.0)
              / answerable.Count;

        var falseRetrieval = noAnswer.Count == 0
            ? 0.0
            : noAnswer.Count(outcome => outcome.TopScore >= falseRetrievalScoreThreshold) / (double)noAnswer.Count;

        return new RetrievalMetrics(hit, mrr, falseRetrieval, answerable.Count, noAnswer.Count);
    }
}
