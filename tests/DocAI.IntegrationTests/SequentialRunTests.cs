using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using DocAI.Contracts;
using DocAI.Llm;
using DocAI.Monitoring;
using DocAI.Orchestration;
using DocAI.Search;
using DocAI.Tools;

namespace DocAI.IntegrationTests;

/// <summary>
/// T-16: end-to-end sequential runs through the real agent executor. The plan is
/// created via POST /api/tasks (planner reply scripted), approved, and run; the
/// MutableStepExecutor seam is pointed at the app's RealStepExecutor so the fake chat
/// client records every agent prompt. Asserts strict plan order, context chaining,
/// persisted execution rows, fail-fast semantics, and the full event sequence.
/// </summary>
[Collection("Integration")]
public sealed class SequentialRunTests(DocAIApp app) : IAsyncLifetime
{
    const string DocText = "paragraph one about retrieval plans ZEBRA-CONTEXT-MARKER\n\nparagraph two about vector search";
    static readonly string[] StepIds = ["s1", "s2", "s3"];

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
              "dependsOn": ["s1"] },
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

    async Task WaitForDeliverableAsync(string runId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if ((await app.Client.GetAsync($"/api/runs/{runId}/deliverable")).StatusCode == System.Net.HttpStatusCode.OK)
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} never produced a deliverable within 10s");
    }

    static string StepPrompt(IReadOnlyList<ChatMessage> messages)
    {
        var user = messages.Last(m => m.Role == "user");
        return user.Content;
    }

    [Fact]
    public async Task SequentialRun_CompletesInPlanOrder_WithContextChaining_AndOrderedEvents()
    {
        var docId = await UploadDocAsync();
        var planId = await CreateApprovedPlanAsync(docId);
        app.StepExecutor.Inner = RealExecutor();
        var chat = new StepReplyChatClient();
        app.Chat.Inner = chat;

        var runId = await StartRunAsync(planId);
        var run = await WaitForRunStatusAsync(app.Client, runId, "completed");

        Assert.Null(run.GetProperty("error").GetString());
        var executions = run.GetProperty("executions").EnumerateArray().ToList();
        Assert.Equal(StepIds, executions.Select(e => e.GetProperty("stepId").GetString()).ToArray());
        Assert.All(executions, e =>
        {
            Assert.Equal("succeeded", e.GetProperty("status").GetString());
            Assert.Equal(1, e.GetProperty("attempt").GetInt32());
        });
        Assert.Equal(
            ["done-s1", "done-s2", "done-s3"],
            executions.Select(e => e.GetProperty("output").GetString()).ToArray());

        // Strict order + context chaining: each recorded STEP prompt belongs to the next
        // step and carries the previous step's output (and the scoped doc chunks). The
        // consolidator (T-20) also calls the chat client afterwards — filter to prompts
        // that carry a step id.
        Assert.Equal(StepIds, chat.Requests
            .Where(r => StepIdInPrompt.IsMatch(r.First(m => m.Role == "system").Content))
            .Select(r => StepIdInPrompt
            .Match(r.First(m => m.Role == "system").Content).Groups[1].Value).ToArray());
        Assert.Contains("collect the context", StepPrompt(chat.Requests[0]));
        Assert.Contains("ZEBRA-CONTEXT-MARKER", StepPrompt(chat.Requests[0]));

        Assert.Contains("analyze the findings", StepPrompt(chat.Requests[1]));
        Assert.Contains("done-s1", StepPrompt(chat.Requests[1]));

        Assert.Contains("write the report", StepPrompt(chat.Requests[2]));
        Assert.Contains("done-s1", StepPrompt(chat.Requests[2]));
        Assert.Contains("done-s2", StepPrompt(chat.Requests[2]));

        // T-20 consolidation runs asynchronously after run.completed; wait for the
        // deliverable to exist so the deliverable event is guaranteed to be buffered
        // before the event stream is read (deterministic ordering, KI-01a/D-14).
        await WaitForDeliverableAsync(runId);

        var events = await ReadEventsAsync(runId);
        var types = events.Select(e => e.Type).ToArray();
        Assert.Equal(
        [
            "run.started",
            "step.started", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "run.completed",
            // T-20 consolidation publishes the deliverable after run.completed.
            "deliverable",
        ], events.Select(e => e.Type).ToArray());
        Assert.Equal([1, 2, 3], events
            .Where(e => e.Type == "run.progress")
            .Select(e => e.Payload.GetProperty("completedSteps").GetInt32()).ToArray());
        Assert.All(events.Where(e => e.Type == "run.progress"),
            e => Assert.Equal(3, e.Payload.GetProperty("totalSteps").GetInt32()));
    }

    [Fact]
    public async Task SequentialRun_FailingStep_FailsRun_PreservesEarlierOutputs_PublishesRunFailed()
    {
        var docId = await UploadDocAsync();
        var planId = await CreateApprovedPlanAsync(docId);
        app.StepExecutor.Inner = RealExecutor();
        var chat = new StepReplyChatClient { ThrowOnStepId = "s2" };
        app.Chat.Inner = chat;

        var runId = await StartRunAsync(planId);
        var run = await WaitForRunStatusAsync(app.Client, runId, "failed");

        Assert.Equal("llm boom", run.GetProperty("error").GetString());
        var executions = run.GetProperty("executions").EnumerateArray().ToList();
        Assert.Equal(3, executions.Count);
        Assert.Equal("succeeded", executions[0].GetProperty("status").GetString());
        Assert.Equal("done-s1", executions[0].GetProperty("output").GetString());
        Assert.Equal("failed", executions[1].GetProperty("status").GetString());
        Assert.Equal("skipped", executions[2].GetProperty("status").GetString());

        // Earlier outputs remain retrievable via GET /api/runs/{id}; the failed step
        // records the error; s3 was never executed (queued until the run failed, then
        // left unexecuted).
        Assert.Equal(new string?[] { "done-s1", "llm boom", null }, executions.Select(e =>
            e.GetProperty("output").ValueKind == JsonValueKind.Null ? null : e.GetProperty("output").GetString()).ToArray());

        var events = await ReadEventsAsync(runId);
        var types = events.Select(e => e.Type).ToArray();
        Assert.DoesNotContain("run.completed", types);
        Assert.Equal(
        [
            "run.started",
            "step.started", "step.output", "run.progress",
            "step.started",
            "run.failed",
        ], types);
    }

    /// <summary>
    /// Records every completion request and replies "done-&lt;stepId&gt;" (extracted from the
    /// system prompt), so each step's output is distinguishable for chaining asserts.
    /// </summary>
    sealed class StepReplyChatClient : IChatClient
    {
        public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];
        public string? ThrowOnStepId { get; set; }

        public Task<ChatCompletion> CompleteAsync(
            IReadOnlyList<ChatMessage> messages, IReadOnlyList<ChatTool>? tools, bool jsonMode,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(messages);
            var stepId = StepIdInPrompt.Match(
                messages.FirstOrDefault(m => m.Role == "system")?.Content ?? "").Groups[1].Value;
            if (ThrowOnStepId is not null && stepId == ThrowOnStepId)
                throw new InvalidOperationException("llm boom");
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
