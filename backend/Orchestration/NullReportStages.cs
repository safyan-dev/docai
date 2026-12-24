namespace DocAI.Orchestration;

/// <summary>Placeholder verifier/writer until tasks 13–13 are wired.</summary>
public sealed class NullReportStages : IReportVerifierStage, IReportWriterStage
{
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