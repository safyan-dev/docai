namespace DocAI.Orchestration;

public interface IReportPipeline
{
    IAsyncEnumerable<ReportEvent> RunAsync(
        string sessionId,
        string prompt,
        CancellationToken cancellationToken = default);
}

public interface IReportWorkerStage
{
    Task<IReadOnlyList<ReportDocumentFinding>> CollectDocumentFindingsAsync(
        string sessionId,
        IReadOnlyList<string> documentIds,
        string prompt,
        CancellationToken cancellationToken = default);
}

public interface IReportVerifierStage
{
    Task<IReadOnlyList<VerifiedReportClaim>> RunVerifierAsync(
        IReadOnlyList<ReportDocumentFinding> findings,
        CancellationToken cancellationToken = default);
}

public interface IReportWriterStage
{
    Task<DeliverableContent> RunWriterAsync(
        string prompt,
        IReadOnlyList<VerifiedReportClaim> claims,
        CancellationToken cancellationToken = default);
}