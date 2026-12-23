namespace DocAI.Evals;

/// <summary>Hard quality gates plus stored-baseline regression checks. Pure functions.</summary>
public static class Baseline
{
    const double Epsilon = 1e-9;

    /// <summary>Threshold violations: metrics below the mandatory gates (applied in every mode).</summary>
    public static IReadOnlyList<string> Violations(
        RetrievalMetrics metrics,
        double postConditionPassRate,
        BaselineThresholds thresholds)
    {
        var violations = new List<string>();
        if (metrics.HitAt4 < thresholds.HitAt4Min - Epsilon)
            violations.Add($"hit@4 {metrics.HitAt4:F3} below required {thresholds.HitAt4Min:F2}");
        if (metrics.Mrr < thresholds.MrrMin - Epsilon)
            violations.Add($"MRR {metrics.Mrr:F3} below required {thresholds.MrrMin:F2}");
        if (metrics.FalseRetrievalRate > thresholds.FalseRetrievalMax + Epsilon)
            violations.Add($"false-retrieval {metrics.FalseRetrievalRate:F3} above allowed {thresholds.FalseRetrievalMax:F2}");
        if (postConditionPassRate < thresholds.PostConditionPassMin - Epsilon)
            violations.Add($"post-condition pass rate {postConditionPassRate:F3} below required {thresholds.PostConditionPassMin:F2}");
        return violations;
    }

    /// <summary>
    /// Threshold violations plus regressions against a stored baseline. The hard thresholds apply
    /// even when the stored baseline itself is weaker — a weak baseline never blesses a weak run.
    /// </summary>
    public static IReadOnlyList<string> Regressions(
        RetrievalMetrics metrics,
        double postConditionPassRate,
        StoredBaseline stored,
        BaselineThresholds? thresholds = null,
        double epsilon = 1e-6)
    {
        var regressions = new List<string>(Violations(metrics, postConditionPassRate, thresholds ?? EvalDefaults.Thresholds));

        if (metrics.HitAt4 < stored.HitAt4 - epsilon)
            regressions.Add($"hit@4 {metrics.HitAt4:F3} regressed from stored {stored.HitAt4:F3}");
        if (metrics.Mrr < stored.Mrr - epsilon)
            regressions.Add($"MRR {metrics.Mrr:F3} regressed from stored {stored.Mrr:F3}");
        if (metrics.FalseRetrievalRate > stored.FalseRetrievalRate + epsilon)
            regressions.Add($"false-retrieval {metrics.FalseRetrievalRate:F3} regressed from stored {stored.FalseRetrievalRate:F3}");
        if (postConditionPassRate < stored.PostConditionPassRate - epsilon)
            regressions.Add($"post-condition pass rate {postConditionPassRate:F3} regressed from stored {stored.PostConditionPassRate:F3}");

        return regressions;
    }
}
