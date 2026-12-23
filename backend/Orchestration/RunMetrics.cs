namespace DocAI.Orchestration;

/// <summary>
/// T-23: rollup math derived at mapping time from data already persisted by the
/// store (StartedAtUtc/FinishedAtUtc, token counters) — no schema change.
/// </summary>
public static class RunMetrics
{
    /// <summary>Wall-clock duration in milliseconds between persisted timestamps; null when either is missing.</summary>
    public static double? DurationMs(DateTimeOffset? startedAtUtc, DateTimeOffset? finishedAtUtc) =>
        startedAtUtc is { } started && finishedAtUtc is { } finished
            ? Math.Round((finished - started).TotalMilliseconds, 3)
            : null;
}
