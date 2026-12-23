using Microsoft.Extensions.Options;
using DocAI.Configuration;

namespace DocAI.Orchestration;

/// <summary>
/// T-23: converts a run's recorded token usage into an estimated USD cost using the
/// configured per-model price table (FR-07.5). Estimates only — never a billing figure;
/// null when no price is configured for the chat model.
/// </summary>
public interface IRunCostEstimator
{
    double? EstimatedCostUsd(int promptTokens, int completionTokens);
}

public sealed class RunCostEstimator(
    IOptions<CostEstimateOptions> priceOptions,
    IOptions<LlmOptions> llmOptions) : IRunCostEstimator
{
    public double? EstimatedCostUsd(int promptTokens, int completionTokens)
    {
        if (!priceOptions.Value.ChatModel.TryGetValue(llmOptions.Value.ChatModel, out var price))
            return null;

        return promptTokens / 1_000_000.0 * price.InputUsdPerMillion
             + completionTokens / 1_000_000.0 * price.OutputUsdPerMillion;
    }
}
