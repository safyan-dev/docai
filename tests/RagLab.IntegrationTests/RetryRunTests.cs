using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RagLab.Contracts;
using RagLab.Llm;
using RagLab.Monitoring;
using RagLab.Orchestration;
using RagLab.Search;
using RagLab.Tools;

namespace RagLab.IntegrationTests;

/// <summary>
/// T-17: end-to-end retry runs through the real app host. A step's retryPolicy
/// (maxAttempts 2, backoff 0) makes the run worker retry a failing agent step once;
/// the fake chat client fails the step's first completion and succeeds on the retry.
/// Asserts the retry succeeds (attempt=2, step.retrying, one step.output, progress
/// counts steps, consolidation still runs), that the retry prompt carries the prior
/// error, and that exhausting attempts fails the run once with the last error and
/// leaves no deliverable.
/// </summary>
[Collection("Integration")]
public sealed class RetryRunTests(RagLabApp app) : IAsyncLifetime
{
    const string DocText = "paragraph one about retrieval plans RETRY-CONTEXT-MARKER\n\nparagraph two about vector search";

    static readonly Regex StepIdInPrompt = new(@"step '([^']+)'", RegexOptions.Compiled);

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    static string PlanJson(string docId) => $$"""
        {
          "goal": "summarize the document",
          "steps": [
            { "id": "s1", "agent": "retriever", "title": "collect", "instruction": "collect the context",
              "tools": ["search_docs"], "inputScope": { "documentIds": ["{{docId}}"] } },
            { "id": "s2", "agent": "analyzer", "title": "analyze", "instruction": "analyze the findings",
              "dependsOn": ["s1"], "retryPolicy": { "maxAttempts": 2, "backoffSeconds": 0 } },
            { "id": "s3", "agent": "writer", "title": "write", "instruction": "write the report",
              "dependsOn": ["s2"] }
          ]
        }
        """;

    RealStepExecutor RealExecutor() => new(
        app.Services.GetRequiredService<IChatClient>(),
        app.Services.GetRequiredService<IRunStore>(),
        app.Services.GetRequiredService<IToolRegistry>(),
        app.Services.GetRequiredService<IEmbeddingClient>(),
        app.Services.GetRequiredService<IVectorSearch>());

    async Task<string> UploadDocAsync()
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(DocText, Encoding.UTF8, "text/plain"), "file", "notes.txt");
        var response = await app.Client.PostAsync("/api/docs", form);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("id").GetString()!;
    }

    async Task<string> CreateApprovedPlanAsync(string docId)
    {
        app.Chat.Inner = new FakeChatClient { Reply = PlanJson(docId) };
        var created = await app.Client.PostAsJsonAsync("/api/tasks", new { task = "summarize", documentIds = new[] { docId } });
        created.EnsureSuccessStatusCode();
        var planId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("planId").GetString()!;

        (await app.Client.PostAsJsonAsync($"/api/plans/{planId}/submit", new { })).EnsureSuccessStatusCode();
        (await app.Client.PostAsJsonAsync($"/api/plans/{planId}/approve", new { approvedBy = "tester" })).EnsureSuccessStatusCode();
        return planId;
    }

    async Task<string> StartRunAsync(string planId)
    {
        var created = await app.Client.PostAsJsonAsync($"/api/plans/{planId}/runs", new { });
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("runId").GetString()!;
    }

    static async Task<JsonElement> WaitForRunStatusAsync(HttpClient client, string runId, string status)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var run = await GetRunAsync(client, runId);
            if (run.GetProperty("status").GetString() == status) return run;
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} did not reach {status} within 10s");
    }

    static async Task<JsonElement> GetRunAsync(HttpClient client, string runId)
    {
        using var response = await client.GetAsync($"/api/runs/{runId}");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    async Task<HttpStatusCode> WaitForDeliverableStatusAsync(string runId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        var status = HttpStatusCode.NotFound;
        while (DateTime.UtcNow < deadline)
        {
            status = (await app.Client.GetAsync($"/api/runs/{runId}/deliverable")).StatusCode;
            if (status == HttpStatusCode.OK) return status;
            await Task.Delay(50);
        }
        return status;
    }

    async Task<List<(string Type, JsonElement Payload)>> ReadEventsAsync(string runId)
    {
        var hub = app.Services.GetRequiredService<EventHub>();
        var events = new List<(string, JsonElement)>();
        await foreach (var envelope in hub.SubscribeAsync(runId))
        {
            if (envelope.Type == EventHub.SnapshotComplete) break;
            events.Add((envelope.Type, envelope.Payload));
        }
        return events;
    }

    [Fact]
    public async Task RetryRun_StepFailsOnceThenSucceeds_Completes_WithRetryingEvent_AndDeliverable()
    {
        var docId = await UploadDocAsync();
        var planId = await CreateApprovedPlanAsync(docId);
        app.StepExecutor.Inner = RealExecutor();
        var chat = new RetryChatClient { FailingStepId = "s2", FailuresRemaining = 1 };
        app.Chat.Inner = chat;

        var runId = await StartRunAsync(planId);
        var run = await WaitForRunStatusAsync(app.Client, runId, "completed");

        Assert.Null(run.GetProperty("error").GetString());
        var executions = run.GetProperty("executions").EnumerateArray().ToList();
        Assert.Equal(["s1", "s2", "s3"], executions.Select(e => e.GetProperty("stepId").GetString()).ToArray());
        Assert.Equal(1, executions[0].GetProperty("attempt").GetInt32());
        Assert.Equal("succeeded", executions[0].GetProperty("status").GetString());
        // ONE execution row per step; Attempt holds the final attempt count.
        Assert.Equal(2, executions[1].GetProperty("attempt").GetInt32());
        Assert.Equal("succeeded", executions[1].GetProperty("status").GetString());
        Assert.Equal("done-s2", executions[1].GetProperty("output").GetString());
        Assert.Equal(1, executions[2].GetProperty("attempt").GetInt32());

        var events = await ReadEventsAsync(runId);
        var types = events.Select(e => e.Type).ToArray();
        // The T-20 deliverable event may land asynchronously after run.completed inside
        // this read window; assert the run's own event sequence.
        Assert.Equal(
        [
            "run.started",
            "step.started", "step.output", "run.progress",
            "step.started", "step.retrying", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "run.completed",
        ], types.TakeWhile(t => t != "deliverable").ToArray());
        Assert.InRange(types.Count(t => t == "deliverable"), 0, 1);

        // step.output published once for the final successful attempt only.
        Assert.Equal(1, events.Count(e =>
            e.Type == "step.output" && e.Payload.GetProperty("stepId").GetString() == "s2"));
        var retrying = Assert.Single(events, e => e.Type == "step.retrying").Payload;
        Assert.Equal("s2", retrying.GetProperty("stepId").GetString());
        Assert.Equal(2, retrying.GetProperty("attempt").GetInt32());
        Assert.Equal("llm boom", retrying.GetProperty("error").GetString());

        // run.progress counts steps, not attempts.
        Assert.Equal([1, 2, 3], events
            .Where(e => e.Type == "run.progress")
            .Select(e => e.Payload.GetProperty("completedSteps").GetInt32()).ToArray());
        Assert.All(events.Where(e => e.Type == "run.progress"),
            e => Assert.Equal(3, e.Payload.GetProperty("totalSteps").GetInt32()));

        // T-20 consolidation still runs when every step eventually succeeded.
        Assert.Equal(HttpStatusCode.OK, await WaitForDeliverableStatusAsync(runId));
    }

    [Fact]
    public async Task RetryRun_RetryPromptCarriesPriorError()
    {
        var docId = await UploadDocAsync();
        var planId = await CreateApprovedPlanAsync(docId);
        app.StepExecutor.Inner = RealExecutor();
        var chat = new RetryChatClient { FailingStepId = "s2", FailuresRemaining = 1 };
        app.Chat.Inner = chat;

        var runId = await StartRunAsync(planId);
        await WaitForRunStatusAsync(app.Client, runId, "completed");

        var s2Requests = chat.Requests
            .Where(r => StepIdInPrompt.Match(r.FirstOrDefault(m => m.Role == "system")?.Content ?? "").Groups[1].Value == "s2")
            .ToList();
        Assert.Equal(2, s2Requests.Count);

        static string UserContent(IReadOnlyList<ChatMessage> messages) =>
            messages.Last(m => m.Role == "user").Content;

        Assert.DoesNotContain("llm boom", UserContent(s2Requests[0]));
        Assert.Contains("llm boom", UserContent(s2Requests[1]));
    }

    [Fact]
    public async Task RetryRun_AllAttemptsFail_FailsRunWithLastError_NoDeliverable()
    {
        var docId = await UploadDocAsync();
        var planId = await CreateApprovedPlanAsync(docId);
        app.StepExecutor.Inner = RealExecutor();
        var chat = new RetryChatClient { FailingStepId = "s2", FailuresRemaining = 99 };
        app.Chat.Inner = chat;

        var runId = await StartRunAsync(planId);
        var run = await WaitForRunStatusAsync(app.Client, runId, "failed");

        Assert.Equal("llm boom", run.GetProperty("error").GetString());
        var executions = run.GetProperty("executions").EnumerateArray().ToList();
        Assert.Equal(3, executions.Count);
        Assert.Equal("succeeded", executions[0].GetProperty("status").GetString());
        Assert.Equal("done-s1", executions[0].GetProperty("output").GetString());
        Assert.Equal(2, executions[1].GetProperty("attempt").GetInt32());
        Assert.Equal("failed", executions[1].GetProperty("status").GetString());
        Assert.Equal("llm boom", executions[1].GetProperty("output").GetString());
        Assert.Equal("skipped", executions[2].GetProperty("status").GetString());

        var events = await ReadEventsAsync(runId);
        var types = events.Select(e => e.Type).ToArray();
        // run.failed exactly once — not once per attempt; no run.completed.
        Assert.Equal(1, types.Count(t => t == "run.failed"));
        Assert.DoesNotContain("run.completed", types);
        Assert.Equal(
        [
            "run.started",
            "step.started", "step.output", "run.progress",
            "step.started", "step.retrying",
            "run.failed",
        ], types);
        Assert.Equal("llm boom", Assert.Single(events, e => e.Type == "run.failed").Payload.GetProperty("error").GetString());

        // T-20 hook not invoked: failed runs have no deliverable.
        Assert.Equal(HttpStatusCode.NotFound, await WaitForDeliverableStatusAsync(runId));
    }

    /// <summary>
    /// Records every completion request and replies "done-&lt;stepId&gt;" (from the system
    /// prompt). Throws the "llm boom" exception for <see cref="FailingStepId"/> while
    /// <see cref="FailuresRemaining"/> is above zero, so a retry can succeed.
    /// </summary>
    sealed class RetryChatClient : IChatClient
    {
        public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];
        public string? FailingStepId { get; init; }
        public int FailuresRemaining { get; set; }

        public Task<ChatCompletion> CompleteAsync(
            IReadOnlyList<ChatMessage> messages, IReadOnlyList<ChatTool>? tools, bool jsonMode,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(messages);
            var stepId = StepIdInPrompt.Match(
                messages.FirstOrDefault(m => m.Role == "system")?.Content ?? "").Groups[1].Value;
            if (stepId == FailingStepId && FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new InvalidOperationException("llm boom");
            }
            return Task.FromResult(new ChatCompletion($"done-{stepId}"));
        }

        public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default) =>
            CompleteAsync(messages, null, jsonMode: false, cancellationToken);

        public IAsyncEnumerable<ChatStreamChunk> StreamAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default) =>
            StreamAsync(messages, null, cancellationToken);

        public IAsyncEnumerable<ChatStreamChunk> StreamAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ChatTool>? tools, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("step runner uses non-streaming completion");
    }
}
