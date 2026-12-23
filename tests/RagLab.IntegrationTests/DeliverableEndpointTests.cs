using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RagLab.Contracts;
using RagLab.Data;
using RagLab.Llm;
using RagLab.Monitoring;
using RagLab.Orchestration;
using RagLab.Search;

namespace RagLab.IntegrationTests;

/// <summary>
/// T-20: end-to-end deliverable consolidation against the real app host — a completed
/// run produces exactly one verified deliverable, GET /api/runs/{id}/deliverable and
/// /download serve it, the "deliverable" event is published, and non-completed or
/// failed runs have no deliverable (404).
/// </summary>
[Collection("Integration")]
public sealed class DeliverableEndpointTests(RagLabApp app) : IAsyncLifetime
{
    const string ChunkA = "Quarterly revenue grew by 12 percent in fiscal 2024";
    const string ChunkB = "Quarterly revenue fell by 5 percent in fiscal 2024";

    const string PlanJson = """
        {
          "goal": "summarize fiscal 2024 performance",
          "steps": [
            { "id": "s1", "agent": "retriever", "title": "collect", "instruction": "retrieve quarterly data",
              "tools": ["search_docs"] },
            { "id": "s2", "agent": "writer", "title": "write", "instruction": "write summary",
              "dependsOn": ["s1"], "tools": ["summarize"] }
          ],
          "deliverable": { "title": "Fiscal 2024 Report", "format": "report" }
        }
        """;

    const string ReportText = """
        The company had a strong fiscal 2024. Revenue was "Quarterly revenue grew by 12 percent in fiscal 2024" [1].
        Revenue "grew by 12 percent" [1] [2]. Risks remain for next quarter [2].
        """;

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Seeds one document with two deterministic chunks (source [1] and [2] of the report).</summary>
    void SeedDocument()
    {
        var embeddings = app.Services.GetRequiredService<IEmbeddingClient>();
        var vector = embeddings.EmbedAsync(["seed"]).GetAwaiter().GetResult()[0];
        app.Services.GetRequiredService<IVectorStore>().Add(
        [
            new("doc-t20", "quarterly-report.md", 0, ChunkA, vector),
            new("doc-t20", "quarterly-report.md", 1, ChunkB, vector),
        ]);
    }

    async Task<string> CreateApprovedPlanAsync()
    {
        app.Chat.Inner = new FakeChatClient { Reply = PlanJson };
        var created = await app.Client.PostAsJsonAsync("/api/tasks", new
        {
            task = "summarize fiscal 2024",
            documentIds = new[] { "doc-t20" },
        });
        created.EnsureSuccessStatusCode();
        var planId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("planId").GetString()!;
        (await app.Client.PostAsJsonAsync($"/api/plans/{planId}/submit", new { })).EnsureSuccessStatusCode();
        (await app.Client.PostAsJsonAsync($"/api/plans/{planId}/approve", new { approvedBy = "tester" })).EnsureSuccessStatusCode();
        return planId;
    }

    async Task<string> StartRunAsync(string planId)
    {
        app.Chat.Inner = new FakeChatClient { Reply = ReportText };
        var created = await app.Client.PostAsJsonAsync($"/api/plans/{planId}/runs", new { });
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("runId").GetString()!;
    }

    async Task<string> RunToCompletionAsync()
    {
        SeedDocument();
        var planId = await CreateApprovedPlanAsync();
        var runId = await StartRunAsync(planId);
        await WaitForRunStatusAsync(runId, "completed");
        await WaitForDeliverableAsync(runId);
        return runId;
    }

    async Task WaitForRunStatusAsync(string runId, string status)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var run = await app.Client.GetFromJsonAsync<JsonElement>($"/api/runs/{runId}");
            if (run.GetProperty("status").GetString() == status) return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} did not reach {status} within 10s");
    }

    async Task WaitForDeliverableAsync(string runId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if ((await app.Client.GetAsync($"/api/runs/{runId}/deliverable")).StatusCode == HttpStatusCode.OK)
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} never produced a deliverable within 10s");
    }

    async Task<List<string>> ReadEventTypesAsync(string runId, string waitFor)
    {
        var hub = app.Services.GetRequiredService<EventHub>();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var types = new List<string>();
            await foreach (var envelope in hub.SubscribeAsync(runId))
            {
                if (envelope.Type == EventHub.SnapshotComplete) break;
                types.Add(envelope.Type);
            }
            if (types.Contains(waitFor)) return types;
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} never published '{waitFor}' within 10s");
    }

    async Task<int> CountDeliverablesAsync(string runId)
    {
        var dbFactory = app.Services.GetRequiredService<IDbContextFactory<RagDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Deliverables.CountAsync(d => d.RunId == runId);
    }

    [Fact]
    public async Task CompletedRun_DeliverableEndpointServesTitleContentReferencesAndVerification()
    {
        var runId = await RunToCompletionAsync();

        var response = await app.Client.GetAsync($"/api/runs/{runId}/deliverable");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(runId, body.GetProperty("runId").GetString());
        Assert.Equal("Fiscal 2024 Report", body.GetProperty("title").GetString());
        Assert.Equal("report", body.GetProperty("format").GetString());

        var content = body.GetProperty("content").GetString()!;
        Assert.Contains("Revenue was \"Quarterly revenue grew by 12 percent in fiscal 2024\" [1]", content);
        Assert.Contains("Revenue \"grew by 12 percent\" [1] [2]. (conflicting)", content);
        Assert.Contains("The company had a strong fiscal 2024. (unverified)", content);
        Assert.Contains("## Verification legend", content);
        Assert.Contains("✓ verified: 1 · ○ unverified: 2 · ⚡ conflicting: 1", content);
        Assert.Contains("- [1] quarterly-report.md: \"" + ChunkA + "\"", content);
        Assert.Contains("- [2] quarterly-report.md: \"" + ChunkB + "\"", content);

        var verification = body.GetProperty("verification");
        Assert.Equal(4, verification.GetProperty("total").GetInt32());
        Assert.Equal(1, verification.GetProperty("verified").GetInt32());
        Assert.Equal(2, verification.GetProperty("unverified").GetInt32());
        Assert.Equal(1, verification.GetProperty("conflicting").GetInt32());

        var references = body.GetProperty("references");
        Assert.Equal(2, references.GetArrayLength());
        var source1 = references.EnumerateArray().First(s => s.GetProperty("n").GetInt32() == 1);
        var source2 = references.EnumerateArray().First(s => s.GetProperty("n").GetInt32() == 2);
        Assert.Equal("quarterly-report.md", source1.GetProperty("docName").GetString());
        Assert.Equal(0, source1.GetProperty("chunkIndex").GetInt32());
        Assert.Equal([2, 3], source1.GetProperty("citedBy").EnumerateArray().Select(c => c.GetInt32()).ToArray());
        Assert.Equal([3, 4], source2.GetProperty("citedBy").EnumerateArray().Select(c => c.GetInt32()).ToArray());
    }

    [Fact]
    public async Task CompletedRun_DownloadReturnsMarkdownWithCitationAppendix()
    {
        var runId = await RunToCompletionAsync();

        var response = await app.Client.GetAsync($"/api/runs/{runId}/deliverable/download");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/markdown", response.Content.Headers.ContentType?.MediaType);

        var markdown = await response.Content.ReadAsStringAsync();
        Assert.Contains("## References", markdown);
        Assert.Contains("[1] quarterly-report.md (chunk 0) — cited by claims 2, 3", markdown);
        Assert.Contains("[2] quarterly-report.md (chunk 1) — cited by claims 3, 4", markdown);
        Assert.Contains("## Verification legend", markdown);
    }

    [Fact]
    public async Task CompletedRun_PublishesDeliverableEvent_AndRepeatedConsolidationDoesNotDuplicate()
    {
        var runId = await RunToCompletionAsync();

        var types = await ReadEventTypesAsync(runId, "deliverable");
        Assert.Equal(
        [
            "run.started",
            "step.started", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "run.completed",
            "deliverable",
        ], types);

        var consolidator = app.Services.GetRequiredService<IConsolidator>();
        await consolidator.ConsolidateAsync(runId);
        await consolidator.ConsolidateAsync(runId);

        Assert.Equal(1, await CountDeliverablesAsync(runId));
    }

    [Fact]
    public async Task UnknownRun_DeliverableAndDownload_Return404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/api/runs/nope/deliverable")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync("/api/runs/nope/deliverable/download")).StatusCode);
    }

    [Fact]
    public async Task NonCompletedRun_HasNoDeliverable()
    {
        SeedDocument();
        var planId = await CreateApprovedPlanAsync();
        var runStore = app.Services.GetRequiredService<IRunStore>();

        var pending = await runStore.CreateRunAsync(planId);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync($"/api/runs/{pending.Id}/deliverable")).StatusCode);
    }

    [Fact]
    public async Task FailedRun_HasNoDeliverable()
    {
        SeedDocument();
        var planId = await CreateApprovedPlanAsync();
        app.StepExecutor.Inner = new FailingStepExecutor();
        try
        {
            var runId = await StartRunAsync(planId);
            await WaitForRunStatusAsync(runId, "failed");
            Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync($"/api/runs/{runId}/deliverable")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync($"/api/runs/{runId}/deliverable/download")).StatusCode);
        }
        finally
        {
            app.StepExecutor.Inner = new NoOpStepExecutor();
        }
    }

    [Fact]
    public async Task CancelledRun_HasNoDeliverable()
    {
        SeedDocument();
        var planId = await CreateApprovedPlanAsync();
        var released = new TaskCompletionSource();
        app.StepExecutor.Inner = new BlockingStepExecutor(released.Task);
        try
        {
            var runId = await StartRunAsync(planId);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                var run = await app.Client.GetFromJsonAsync<JsonElement>($"/api/runs/{runId}");
                var executions = run.GetProperty("executions").EnumerateArray().ToList();
                if (executions.Count > 0 && executions[0].GetProperty("status").GetString() == "running") break;
                await Task.Delay(50);
            }

            (await app.Client.PostAsync($"/api/runs/{runId}/cancel", content: null)).EnsureSuccessStatusCode();
            released.TrySetResult();
            await WaitForRunStatusAsync(runId, "cancelled");

            Assert.Equal(HttpStatusCode.NotFound, (await app.Client.GetAsync($"/api/runs/{runId}/deliverable")).StatusCode);
        }
        finally
        {
            released.TrySetResult();
            app.StepExecutor.Inner = new NoOpStepExecutor();
        }
    }
}

sealed class FailingStepExecutor : IStepExecutor
{
    public Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new StepExecutionResult(false, null, "scripted failure"));
}
