using DocAI.Guardrails;

namespace DocAI.Orchestration;

public sealed class ReportVerifierStage : IReportVerifierStage
{
    readonly CitationVerifier verifier = new();

    public Task<IReadOnlyList<VerifiedReportClaim>> RunVerifierAsync(
        IReadOnlyList<ReportDocumentFinding> findings,
        CancellationToken cancellationToken = default)
    {
        if (findings.Count == 0)
            return Task.FromResult<IReadOnlyList<VerifiedReportClaim>>([]);

        var sources = findings
            .Select((finding, index) => new SourceChunk(index + 1, finding.DocumentId, finding.DocumentName, finding.Text))
            .ToList();

        var claims = findings
            .Select((finding, index) => new Claim($"\"{finding.Text}\" [{index + 1}]", [index + 1]))
            .ToList();

        var report = verifier.Verify(claims, sources);
        var verified = new List<VerifiedReportClaim>(findings.Count);
        for (var i = 0; i < findings.Count; i++)
        {
            var claim = report.Claims[i];
            verified.Add(new VerifiedReportClaim(claim.Text, claim.Label, findings[i]));
        }

        return Task.FromResult<IReadOnlyList<VerifiedReportClaim>>(verified);
    }
}