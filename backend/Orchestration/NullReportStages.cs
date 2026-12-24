namespace DocAI.Orchestration;

/// <summary>Placeholder worker/verifier/writer until report stages are wired (tasks 12–13).</summary>
public sealed class NullReportStages : IReportWorkerStage, IReportVerifierStage, IReportWriterStage
{
    public Task<IReadOnlyList<ReportDocumentFinding>> RunWorkersAsync(
        string sessionId,
        IReadOnlyList<string> documentIds,
        string prompt,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ReportDocumentFinding>>([]);

    public Task<IReadOnlyList<VerifiedReportClaim>> RunVerifierAsync(
        IReadOnlyList<ReportDocumentFinding> findings,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<VerifiedReportClaim>>([]);

    public Task<string> RunWriterAsync(
        string prompt,
        IReadOnlyList<VerifiedReportClaim> claims,
        CancellationToken cancellationToken = default) =>
        Task.FromResult("# Report\n\n_No findings yet._");
}