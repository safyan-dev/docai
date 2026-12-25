using DocAI.Configuration;
using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Guardrails;
using DocAI.Orchestration;
using Microsoft.Extensions.Options;
using Xunit;

namespace DocAI.UnitTests;

public sealed class ReportPipelineTests
{
    const string SessionId = "report-session";

    static SearchMemoryVectorStore SeedStore()
    {
        var store = new SearchMemoryVectorStore();
        store.Add(SessionId, [new Chunk("d1", "alpha.txt", 0, "alpha fact", [1f, 0f])]);
        store.Add(SessionId, [new Chunk("d2", "beta.txt", 0, "beta fact", [0f, 1f])]);
        return store;
    }

    static async Task<List<ReportEvent>> CollectAsync(IAsyncEnumerable<ReportEvent> stream)
    {
        var events = new List<ReportEvent>();
        await foreach (var reportEvent in stream)
            events.Add(reportEvent);
        return events;
    }

    [Fact]
    public async Task RunAsync_emits_each_stage_start_and_complete_then_done()
    {
        var store = SeedStore();
        var stages = new PassThroughReportStages();
        var pipeline = new ReportPipeline(store, stages, stages, stages, Options.Create(new LlmOptions()));

        var events = await CollectAsync(pipeline.RunAsync(SessionId, "Compare the documents"));

        var progress = events.OfType<ReportStageProgressEvent>().ToList();
        Assert.Equal(ReportStage.Orchestrate, progress[0].Stage);
        Assert.False(progress[0].Complete);
        Assert.Equal(ReportStage.Orchestrate, progress[1].Stage);
        Assert.True(progress[1].Complete);
        Assert.Equal(ReportStage.Writer, progress[^1].Stage);
        Assert.True(progress[^1].Complete);
        Assert.IsType<ReportDoneEvent>(events[^1]);
        var done = (ReportDoneEvent)events[^1];
        Assert.Contains("report", done.Markdown, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_with_no_ready_documents_emits_error()
    {
        var store = new SearchMemoryVectorStore();
        var stages = new PassThroughReportStages();
        var pipeline = new ReportPipeline(store, stages, stages, stages, Options.Create(new LlmOptions()));

        var events = await CollectAsync(pipeline.RunAsync("empty-session", "Write a report"));

        var error = Assert.IsType<ReportErrorEvent>(events.OfType<ReportErrorEvent>().Single());
        Assert.Contains("ready", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    sealed class PassThroughReportStages : IReportWorkerStage, IReportVerifierStage, IReportWriterStage
    {
        public Task<IReadOnlyList<ReportDocumentFinding>> CollectDocumentFindingsAsync(
            string sessionId,
            IReadOnlyList<string> documentIds,
            string prompt,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ReportDocumentFinding>>(
            [
                new ReportDocumentFinding(documentIds[0], "alpha.txt", 0, "finding one"),
            ]);

        public Task<IReadOnlyList<VerifiedReportClaim>> RunVerifierAsync(
            IReadOnlyList<ReportDocumentFinding> findings,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VerifiedReportClaim>>(
            [
                new VerifiedReportClaim("finding one", TrustLabel.Verified, findings[0]),
            ]);

        public Task<DeliverableContent> RunWriterAsync(
            string prompt,
            IReadOnlyList<VerifiedReportClaim> claims,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeliverableContent(
                "Session report",
                "markdown",
                "# Session report\n\nGrounded claim [1].",
                "{}",
                new VerificationReport([])));
    }
}