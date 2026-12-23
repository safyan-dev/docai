using Microsoft.Extensions.Options;
using DocAI.Configuration;
using DocAI.Orchestration;

namespace DocAI.UnitTests;

/// <summary>
/// T-23: token/duration/cost rollup math. Durations are derived purely from the
/// persisted StartedAtUtc/FinishedAtUtc timestamps; the USD cost estimate is a pure
/// price-table lookup (clearly labeled estimate, not billing). Both are computed at
/// mapping time — no schema change.
/// </summary>
public sealed class TokenRollupTests
{
    static readonly DateTimeOffset Started = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    static readonly DateTimeOffset Finished = new(2026, 1, 1, 12, 0, 2, TimeSpan.Zero);

    [Fact]
    public void DurationMs_EqualsFinishedMinusStarted()
    {
        Assert.Equal(2000, RunMetrics.DurationMs(Started, Finished));
    }

    [Fact]
    public void DurationMs_SubMillisecond_PreservesFractionalPrecision()
    {
        var finished = Started.AddMilliseconds(0.25);
        Assert.Equal(0.25, RunMetrics.DurationMs(Started, finished));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void DurationMs_MissingTimestamps_ReturnsNull(bool hasStart, bool hasFinish)
    {
        var duration = RunMetrics.DurationMs(
            hasStart ? Started : null,
            hasFinish ? Finished : null);

        Assert.Null(duration);
    }

    [Fact]
    public void CostEstimate_AppliesPerMillionPrices()
    {
        // 20 prompt tokens @ $0.10/1M + 10 completion tokens @ $0.40/1M = $0.000006
        var estimator = Estimator(("gemini-3.5-flash-lite", 0.10, 0.40));

        var cost = estimator.EstimatedCostUsd(promptTokens: 20, completionTokens: 10);

        Assert.NotNull(cost);
        Assert.InRange(cost.Value, 6e-6 - 1e-12, 6e-6 + 1e-12);
    }

    [Fact]
    public void CostEstimate_ZeroTokensWithConfiguredPrice_IsZero()
    {
        var estimator = Estimator(("gemini-3.5-flash-lite", 0.10, 0.40));

        Assert.Equal(0, estimator.EstimatedCostUsd(0, 0));
    }

    [Fact]
    public void CostEstimate_ModelWithoutPrice_ReturnsNull()
    {
        var estimator = Estimator(("gemini-3.5-flash-lite", 0.10, 0.40), chatModel: "unpriced-model");

        Assert.Null(estimator.EstimatedCostUsd(20, 10));
    }

    static RunCostEstimator Estimator(
        (string Model, double InputUsdPerMillion, double OutputUsdPerMillion) price,
        string chatModel = "gemini-3.5-flash-lite")
    {
        var options = new CostEstimateOptions();
        options.ChatModel[price.Model] = new ModelPrice(price.InputUsdPerMillion, price.OutputUsdPerMillion);
        return new RunCostEstimator(
            Options.Create(options),
            Options.Create(new LlmOptions { ChatModel = chatModel }));
    }
}
