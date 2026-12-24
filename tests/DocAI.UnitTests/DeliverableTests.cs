using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Guardrails;
using DocAI.Monitoring;
using DocAI.Orchestration;
using DocAI.Search;

namespace DocAI.UnitTests;

/// <summary>
/// T-20: deliverable consolidation. The report builder is exercised against the
/// FakeChatClient (prompt content, claim labeling, legend, references json) and the
/// run-scoped gating (only completed runs consolidate, exactly one deliverable per
/// run, "deliverable" event) against in-memory fakes.
/// </summary>
public sealed class DeliverableTests
{
    const string VerifiedSpanSource = "Quarterly revenue grew by 12 percent in fiscal 2024";
    const string CounterSource = "Quarterly revenue fell by 5 percent in fiscal 2024";

    static readonly SourceRef Source1 = new(1, "doc-q", "quarterly.md", 0, VerifiedSpanSource);
    static readonly SourceRef Source2 = new(2, "doc-q", "quarterly.md", 1, CounterSource);

    static IReadOnlyList<SourceRef> Sources => [Source1, Source2];

    /// <summary>Claim 1 unverified (no citation), 2 verified, 3 conflicting, 4 unverified (no span).</summary>
    static string ReportText =>
        """
        The company had a strong fiscal 2024. Revenue was "Quarterly revenue grew by 12 percent in fiscal 2024" [1].
        Revenue "grew by 12 percent" [1] [2]. Risks remain for next quarter [2].
        """;

    static IReadOnlyList<StepOutput> Outputs =>
    [
        new("s1", PlanAgent.Retriever, "collected quarterly figures"),
        new("s2", PlanAgent.Writer, "drafted the revenue narrative"),
    ];

    [Fact]
    public async Task Build_prompt_contains_goal_step_outputs_and_source_pool()
    {
        var chat = new FakeChatClient { Reply = "report" };

        await DeliverableBuilder.BuildAsync("summarize fiscal 2024", "Fiscal 2024 Report", "report", Outputs, Sources, chat);

        var prompt = string.Join("\n", chat.LastStreamRequest.Select(m => m.Content));
        Assert.Contains("summarize fiscal 2024", prompt);
        Assert.Contains("collected quarterly figures", prompt);
        Assert.Contains("drafted the revenue narrative", prompt);
        Assert.Contains(VerifiedSpanSource, prompt);
        Assert.Contains(CounterSource, prompt);
        Assert.Contains("[1] quarterly.md (chunk 0)", prompt);
        Assert.False(chat.LastJsonMode);
        Assert.Null(chat.LastTools);
    }

    [Fact]
    public async Task Build_keeps_all_claims_labels_them_inline_and_appends_legend()
    {
        var content = await DeliverableBuilder.BuildAsync("goal", "Fiscal 2024 Report", "report", Outputs, Sources, new FakeChatClient { Reply = ReportText });

        // every claim is kept
        Assert.Contains("The company had a strong fiscal 2024", content.ContentMd);
        Assert.Contains("Risks remain for next quarter", content.ContentMd);
        Assert.Contains("Revenue was \"Quarterly revenue grew by 12 percent in fiscal 2024\" [1]", content.ContentMd);

        // unverified claims marked inline, verified claim left untouched
        Assert.Contains("The company had a strong fiscal 2024. (unverified)", content.ContentMd);
        Assert.Contains("Risks remain for next quarter [2]. (unverified)", content.ContentMd);
        Assert.DoesNotContain("Revenue was \"Quarterly revenue grew by 12 percent in fiscal 2024\" [1]. (unverified)", content.ContentMd);

        // conflicting claim quotes BOTH source texts inline
        Assert.Contains("Revenue \"grew by 12 percent\" [1] [2]. (conflicting)", content.ContentMd);
        Assert.Contains($"- [1] quarterly.md: \"{VerifiedSpanSource}\"", content.ContentMd);
        Assert.Contains($"- [2] quarterly.md: \"{CounterSource}\"", content.ContentMd);

        // legend at the end
        Assert.Contains("## Verification legend", content.ContentMd);
        Assert.Contains("✓ verified: 1 · ○ unverified: 2 · ⚡ conflicting: 1", content.ContentMd);
    }

    [Fact]
    public async Task Build_references_json_maps_sources_to_the_claims_that_cited_them()
    {
        var content = await DeliverableBuilder.BuildAsync("goal", "Fiscal 2024 Report", "report", Outputs, Sources, new FakeChatClient { Reply = ReportText });

        var references = JsonSerializer.Deserialize<DeliverableReferences>(
            content.ReferencesJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.NotNull(references);
        Assert.Equal([1, 2], references!.Sources.Select(s => s.N).ToArray());
        var source1 = references.Sources.Single(s => s.N == 1);
        var source2 = references.Sources.Single(s => s.N == 2);
        Assert.Equal("doc-q", source1.DocId);
        Assert.Equal("quarterly.md", source1.DocName);
        Assert.Equal(0, source1.ChunkIndex);
        Assert.Equal([2, 3], source1.CitedBy);
        Assert.Equal([3, 4], source2.CitedBy);

        Assert.Equal(4, references.Verification.Total);
        Assert.Equal(1, references.Verification.Verified);
        Assert.Equal(2, references.Verification.Unverified);
        Assert.Equal(1, references.Verification.Conflicting);
    }

    [Fact]
    public async Task Consolidator_persists_deliverable_publishes_event_and_never_duplicates()
    {
        var (runs, plans, store, documents, chat, hub, consolidator) = Setup();

        var plan = await ApprovedPlanAsync(plans, "Fiscal 2024 Report");
        var run = await runs.CreateRunAsync(plan.Id);
        await AddSucceededExecutionAsync(runs, run.Id, "s1", "collected quarterly figures");
        Assert.True(await runs.ClaimRunAsync(run.Id));
        await runs.CompleteRunAsync(run.Id, 10, 5);

        await consolidator.ConsolidateAsync(run.Id);
        await consolidator.ConsolidateAsync(run.Id); // repeated consolidation must not duplicate

        var deliverable = await store.GetByRunIdAsync(run.Id);
        Assert.NotNull(deliverable);
        Assert.Equal("Fiscal 2024 Report", deliverable!.Title);
        Assert.Equal("report", deliverable.Format);
        Assert.Contains("## Verification legend", deliverable.ContentMd);
        Assert.Contains("Revenue was", deliverable.ContentMd);
        Assert.Contains("\"verified\":1", deliverable.ReferencesJson.Replace(" ", ""));
        Assert.Single(store.Saved);

        Assert.Contains("deliverable", await ReadEventTypesAsync(hub, run.Id));
    }

    [Fact]
    public async Task Consolidator_skips_non_completed_or_unknown_runs()
    {
        var (runs, plans, store, documents, chat, hub, consolidator) = Setup();

        var plan = await ApprovedPlanAsync(plans, "Fiscal 2024 Report");
        var pending = await runs.CreateRunAsync(plan.Id);
        var cancelled = await runs.CreateRunAsync(plan.Id);
        await runs.CancelRunAsync(cancelled.Id);
        var failed = await runs.CreateRunAsync(plan.Id);
        await runs.FailRunAsync(failed.Id, "step failed");

        await consolidator.ConsolidateAsync(pending.Id);
        await consolidator.ConsolidateAsync(cancelled.Id);
        await consolidator.ConsolidateAsync(failed.Id);
        await consolidator.ConsolidateAsync("unknown-run");

        Assert.Empty(store.Saved);
    }

    static (FakeRunStore Runs, InMemoryPlanStore Plans, FakeDeliverableStore Store, FakeDocumentRepository Documents, FakeChatClient Chat, EventHub Hub, IConsolidator Consolidator) Setup()
    {
        var runs = new FakeRunStore();
        var plans = new InMemoryPlanStore();
        var store = new FakeDeliverableStore();
        var documents = new FakeDocumentRepository(
            new DocumentChunks("doc-q", "quarterly.md", default, [new ChunkInfo(0, VerifiedSpanSource), new ChunkInfo(1, CounterSource)]));
        var chat = new FakeChatClient { Reply = ReportText };
        var hub = new EventHub();
        var consolidator = new ReportConsolidator(
            runs, plans, store, documents, chat, hub, NullLogger<ReportConsolidator>.Instance);
        return (runs, plans, store, documents, chat, hub, consolidator);
    }

    static async Task<PlanRecord> ApprovedPlanAsync(InMemoryPlanStore store, string title)
    {
        var plan = new PlanDocument(
            Goal: "summarize fiscal 2024",
            Steps:
            [
                new("s1", PlanAgent.Retriever, "collect", "retrieve quarterly data", [], null, ["search_docs"]),
                new("s2", PlanAgent.Writer, "write", "write summary", ["s1"], null, ["summarize"]),
            ],
            Deliverable: new PlanDeliverable(title, "report"));
        var saved = await store.SaveAsync(plan);
        var approved = await store.UpdateStatusAsync(saved.Id, PlanStatus.Approved, "tester");
        Assert.NotNull(approved);
        return approved!;
    }

    static async Task AddSucceededExecutionAsync(IRunStore runs, string runId, string stepId, string output)
    {
        var added = await runs.AddExecutionsAsync(
        [
            new(0, runId, stepId, PlanAgent.Retriever, "instruction", ExecutionStatus.Queued, 1, null, null, null, 0, 0),
        ]);
        await runs.CompleteExecutionAsync(added[0].Id, ExecutionStatus.Succeeded, output, 0, 0);
    }

    static async Task<List<string>> ReadEventTypesAsync(EventHub hub, string runId)
    {
        var types = new List<string>();
        await foreach (var envelope in hub.SubscribeAsync(runId))
        {
            if (envelope.Type == EventHub.SnapshotComplete) break;
            types.Add(envelope.Type);
        }
        return types;
    }
}

sealed class FakeDeliverableStore : IDeliverableStore
{
    public List<DeliverableRecord> Saved { get; } = [];

    public Task<DeliverableRecord?> GetByRunIdAsync(string runId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Saved.FirstOrDefault(d => d.RunId == runId));

    public Task<DeliverableRecord> SaveAsync(DeliverableRecord deliverable, CancellationToken cancellationToken = default)
    {
        Saved.Add(deliverable);
        return Task.FromResult(deliverable);
    }
}

sealed class FakeDocumentRepository(DocumentChunks doc) : IDocumentRepository
{
    public string Add(string sessionId, IEnumerable<Chunk> chunks) => throw new NotSupportedException();

    public IReadOnlyList<DocumentInfo> GetDocuments() => [new DocumentInfo(doc.Id, doc.Name, doc.Chunks.Count)];

    public IReadOnlyList<DocumentInfo> GetDocuments(string sessionId) => GetDocuments();

    public IReadOnlyList<SessionDocumentStatus> GetSessionDocuments(string sessionId) =>
    [
        new SessionDocumentStatus(doc.Id, doc.Name, doc.Chunks.Count, doc.UploadedAt, IngestStatus.Ready, null),
    ];

    public DocumentChunks? GetChunks(string docId) => doc.Id == docId ? doc : null;

    public void Remove(string docId) { }

    public IReadOnlyList<string> GetReadyDocumentIds(string sessionId) => [doc.Id];
}
