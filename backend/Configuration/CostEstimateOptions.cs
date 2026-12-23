namespace DocAI.Configuration;

public sealed class CostEstimateOptions
{
    public const string SectionName = "CostEstimate";

    /// <summary>
    /// T-23: USD list price per 1M tokens, keyed by chat model name. These figures are
    /// an ESTIMATE for user-facing cost display (FR-07.5), never a billing figure.
    /// </summary>
    public Dictionary<string, ModelPrice> ChatModel { get; set; } = [];
}

public sealed record ModelPrice(double InputUsdPerMillion, double OutputUsdPerMillion);
