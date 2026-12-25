using System.Diagnostics;
using System.Runtime.CompilerServices;
using DocAI.Configuration;
using DocAI.Search;
using Microsoft.Extensions.Options;

namespace DocAI.Orchestration;

public sealed class ReportPipeline(
    IDocumentRepository documents,
    IReportWorkerStage workers,
    IReportVerifierStage verifier,
    IReportWriterStage writer,
    IOptions<LlmOptions> llmOptions) : IReportPipeline
{
    public async IAsyncEnumerable<ReportEvent> RunAsync(
        string sessionId,
        string prompt,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);

        var stopwatch = Stopwatch.StartNew();

        yield return Stage(ReportStage.Orchestrate, complete: false);
        var readyIds = documents.GetReadyDocumentIds(sessionId);
        if (readyIds.Count == 0)
        {
            yield return new ReportErrorEvent("No ready documents in session");
            yield break;
        }

        yield return Stage(ReportStage.Orchestrate, complete: true);

        yield return Stage(ReportStage.Workers, complete: false);
        var findings = await workers.CollectDocumentFindingsAsync(sessionId, readyIds, prompt, cancellationToken).ConfigureAwait(false);
        yield return Stage(ReportStage.Workers, complete: true);

        yield return Stage(ReportStage.Verifier, complete: false);
        var claims = await verifier.RunVerifierAsync(findings, cancellationToken).ConfigureAwait(false);
        yield return Stage(ReportStage.Verifier, complete: true);

        yield return Stage(ReportStage.Writer, complete: false);
        var writerPauseMs = llmOptions.Value.TestFakeReportWriterPauseMs;
        if (writerPauseMs > 0)
            await Task.Delay(writerPauseMs, cancellationToken).ConfigureAwait(false);
        var deliverable = await writer.RunWriterAsync(prompt, claims, cancellationToken).ConfigureAwait(false);
        yield return Stage(ReportStage.Writer, complete: true);

        yield return new ReportDoneEvent(deliverable.ContentMd, deliverable.ReferencesJson, deliverable.Title);

        ReportStageProgressEvent Stage(ReportStage stage, bool complete) =>
            new(stage, complete, stopwatch.ElapsedMilliseconds);
    }
}