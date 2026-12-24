using DocAI.Contracts;
using DocAI.Guardrails;
using DocAI.Llm;
using DocAI.Orchestration;
using Xunit;

namespace DocAI.UnitTests;

public sealed class ReportVerifierWriterTests
{
    [Fact]
    public async Task Verifier_labels_grounded_finding_as_verified()
    {
        var findings = new[]
        {
            new ReportDocumentFinding("d1", "a.txt", 0, "The refund window is thirty days."),
        };

        var verifier = new ReportVerifierStage();
        var claims = await verifier.RunVerifierAsync(findings);

        var claim = Assert.Single(claims);
        Assert.Equal(TrustLabel.Verified, claim.Trust);
    }

    [Fact]
    public async Task Writer_produces_markdown_using_chat_client()
    {
        var chat = new FakeChatClient
        {
            Reply = "# Report\n\n\"The refund window is thirty days.\" [1]\n\n## References\n[1] a.txt",
        };
        var writer = new ReportWriterStage(chat);
        var claims = new[]
        {
            new VerifiedReportClaim(
                "\"The refund window is thirty days.\" [1]",
                TrustLabel.Verified,
                new ReportDocumentFinding("d1", "a.txt", 0, "The refund window is thirty days.")),
        };

        var content = await writer.RunWriterAsync("Summarize refunds", claims);

        Assert.Contains("Report", content.ContentMd);
        Assert.NotEmpty(chat.LastStreamRequest);
    }
}