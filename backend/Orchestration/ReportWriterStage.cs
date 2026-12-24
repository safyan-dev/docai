using DocAI.Guardrails;
using DocAI.Llm;

namespace DocAI.Orchestration;

public sealed class ReportWriterStage(IChatClient chatClient) : IReportWriterStage
{
    public async Task<string> RunWriterAsync(
        string prompt,
        IReadOnlyList<VerifiedReportClaim> claims,
        CancellationToken cancellationToken = default)
    {
        if (claims.Count == 0)
            return "# Report\n\n_No findings to synthesize._";

        var sourceRefs = claims
            .Select((claim, index) => new SourceRef(
                index + 1,
                claim.Source.DocumentId,
                claim.Source.DocumentName,
                claim.Source.ChunkIndex,
                claim.Source.Text))
            .ToList();

        var draft = string.Join(
            "\n\n",
            claims.Select((claim, index) => $"Finding [{index + 1}]: {claim.ClaimText}"));

        var stepOutputs = new[] { new StepOutput("report-workers", PlanAgent.Analyzer, draft) };
        var content = await DeliverableBuilder.BuildAsync(
            prompt,
            "Session report",
            "markdown",
            stepOutputs,
            sourceRefs,
            chatClient,
            cancellationToken).ConfigureAwait(false);

        return content.ContentMd;
    }
}