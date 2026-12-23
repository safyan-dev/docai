using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using DocAI.Contracts;
using DocAI.Monitoring;
using DocAI.Orchestration;

namespace DocAI.IntegrationTests;

/// <summary>
/// T-13: run persistence and the background worker against the real Postgres schema —
/// plan approval gate, POST /api/plans/{id}/runs, worker pickup via the NoOp step
/// executor, event ordering, cancel semantics, single-claim CAS, and restart recovery.
/// </summary>
[Collection("Integration")]
public sealed class RunPersistenceTests(DocAIApp app) : IAsyncLifetime
{
    const string ValidPlanJson = """
        {
          "goal": "summarize doc doc11",
          "steps": [
            { "id": "s1", "agent": "retriever", "title": "collect context", "instruction": "retrieve chunks",
              "tools": ["search_docs"] },
            { "id": "s2", "agent": "writer", "title": "write summary", "instruction": "summarize",
              "dependsOn": ["s1"], "tools": ["summarize"] }
          ]
        }
        """;

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    IRunStore RunStore => app.Services.GetRequiredService<IRunStore>();
    IPlanStore PlanStore => app.Services.GetRequiredService<IPlanStore>();

    async Task<string> CreatePlanAsync()
    {
        app.Chat.Inner = new FakeChatClient { Reply = ValidPlanJson };
        var created = await app.Client.PostAsJsonAsync("/api/tasks", new
        {
            task = "summarize doc11",
            documentIds = new[] { "doc11" },
        });
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("planId").GetString()!;
    }

    async Task<string> CreateApprovedPlanAsync()
    {
        var planId = await CreatePlanAsync();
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

    static async Task WaitForDeliverableAsync(HttpClient client, string runId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if ((await client.GetAsync($"/api/runs/{runId}/deliverable")).StatusCode == HttpStatusCode.OK)
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} never produced a deliverable within 10s");
    }

    static async Task<(HttpStatusCode Status, string Error)> ReadErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var error = body.TryGetProperty("error", out var errorElement)
            ? errorElement.GetString() ?? ""
            : body.GetRawText();
        return (response.StatusCode, error);
    }

    static async Task<JsonElement> GetRunAsync(HttpClient client, string runId)
    {
        using var response = await client.GetAsync($"/api/runs/{runId}");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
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

    static async Task<JsonElement> WaitForExecutionStatusAsync(HttpClient client, string runId, string stepId, string status)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var run = await GetRunAsync(client, runId);
            var executions = run.GetProperty("executions").EnumerateArray().ToList();
            var match = executions.FirstOrDefault(e => e.GetProperty("stepId").GetString() == stepId);
            if (match.ValueKind != JsonValueKind.Undefined && match.GetProperty("status").GetString() == status)
                return run;
            await Task.Delay(50);
        }
        throw new TimeoutException($"execution {stepId} of run {runId} did not reach {status} within 10s");
    }

    static async Task<JsonElement> WaitForExecutionsTerminalAsync(HttpClient client, string runId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var run = await GetRunAsync(client, runId);
            var executions = run.GetProperty("executions").EnumerateArray().ToList();
            if (executions.Count > 0 && executions.All(e =>
                    e.GetProperty("status").GetString() is "succeeded" or "failed" or "skipped"))
                return run;
            await Task.Delay(50);
        }
        throw new TimeoutException($"executions of run {runId} did not settle within 10s");
    }

    async Task<List<string>> ReadEventTypesAsync(string runId)
    {
        var hub = app.Services.GetRequiredService<EventHub>();
        var types = new List<string>();
        await foreach (var envelope in hub.SubscribeAsync(runId))
        {
            if (envelope.Type == EventHub.SnapshotComplete) break;
            types.Add(envelope.Type);
        }
        return types;
    }

    [Fact]
    public async Task ApprovedPlan_RunLifecycle_CompletesWithExecutionsAndOrderedEvents()
    {
        var planId = await CreateApprovedPlanAsync();

        var created = await app.Client.PostAsJsonAsync($"/api/plans/{planId}/runs", new { });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var runBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var runId = runBody.GetProperty("runId").GetString()!;
        Assert.Equal("pending", runBody.GetProperty("status").GetString());

        var run = await WaitForRunStatusAsync(app.Client, runId, "completed");
        Assert.Null(run.GetProperty("error").GetString());
        Assert.Equal(20, run.GetProperty("promptTokens").GetInt32());
        Assert.Equal(10, run.GetProperty("completionTokens").GetInt32());

        // T-20: every completed run also gets a consolidated deliverable
        await WaitForDeliverableAsync(app.Client, runId);

        var executions = run.GetProperty("executions").EnumerateArray().ToList();
        Assert.Equal(2, executions.Count);
        Assert.Equal(["s1", "s2"], executions.Select(e => e.GetProperty("stepId").GetString()).ToArray());
        Assert.All(executions, e => Assert.Equal("succeeded", e.GetProperty("status").GetString()));
        Assert.All(executions, e => Assert.Equal(1, e.GetProperty("attempt").GetInt32()));
        Assert.Equal(
            ["step output: s1", "step output: s2"],
            executions.Select(e => e.GetProperty("output").GetString()).ToArray());

        var types = await ReadEventTypesAsync(runId);
        Assert.Equal(
            [
            "run.started",
            "step.started", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "run.completed",
            "deliverable",
        ], types);

        var list = await app.Client.GetFromJsonAsync<JsonElement>("/api/runs?status=completed");
        Assert.Contains(runId, list.EnumerateArray().Select(e => e.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task DraftPlan_StartRun_Returns409_AndCreatesNoRun()
    {
        var planId = await CreatePlanAsync();

        var response = await app.Client.PostAsJsonAsync($"/api/plans/{planId}/runs", new { });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var (_, error) = await ReadErrorAsync(response);
        Assert.Contains("approved", error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await RunStore.ListRunsAsync());
    }

    [Fact]
    public async Task AwaitingApprovalPlan_StartRun_Returns409()
    {
        var planId = await CreatePlanAsync();
        (await app.Client.PostAsJsonAsync($"/api/plans/{planId}/submit", new { })).EnsureSuccessStatusCode();

        var response = await app.Client.PostAsJsonAsync($"/api/plans/{planId}/runs", new { });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await RunStore.ListRunsAsync());
    }

    [Fact]
    public async Task DiscardedPlan_StartRun_Returns409()
    {
        var planId = await CreatePlanAsync();
        (await app.Client.PostAsJsonAsync($"/api/plans/{planId}/submit", new { })).EnsureSuccessStatusCode();
        (await app.Client.PostAsync($"/api/plans/{planId}/discard", content: null)).EnsureSuccessStatusCode();

        var response = await app.Client.PostAsJsonAsync($"/api/plans/{planId}/runs", new { });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await RunStore.ListRunsAsync());
    }

    [Fact]
    public async Task UnknownPlan_StartRun_Returns404()
    {
        var response = await app.Client.PostAsJsonAsync("/api/plans/nope/runs", new { });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(await RunStore.ListRunsAsync());
    }

    [Fact]
    public async Task DoubleClaim_OnlyOneWorkerWinsThePendingRun()
    {
        var planId = await CreateApprovedPlanAsync();
        var run = await RunStore.CreateRunAsync(planId);

        Assert.True(await RunStore.ClaimRunAsync(run.Id));
        Assert.False(await RunStore.ClaimRunAsync(run.Id));

        var detail = await GetRunAsync(app.Client, run.Id);
        Assert.Equal("running", detail.GetProperty("status").GetString());
        Assert.NotEqual(default, detail.GetProperty("startedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Cancel_PendingRun_TransitionsToCancelled_WithNoExecutions()
    {
        var planId = await CreateApprovedPlanAsync();
        var run = await RunStore.CreateRunAsync(planId);

        var cancel = await app.Client.PostAsync($"/api/runs/{run.Id}/cancel", content: null);

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        var detail = await GetRunAsync(app.Client, run.Id);
        Assert.Equal("cancelled", detail.GetProperty("status").GetString());
        Assert.Equal(0, detail.GetProperty("executions").GetArrayLength());
    }

    [Fact]
    public async Task Cancel_RunningRun_CancelsAndSkipsRemainingSteps()
    {
        var released = new TaskCompletionSource();
        app.StepExecutor.Inner = new BlockingStepExecutor(released.Task);
        try
        {
            var planId = await CreateApprovedPlanAsync();
            var runId = await StartRunAsync(planId);
            await WaitForExecutionStatusAsync(app.Client, runId, "s1", "running");

            var cancel = await app.Client.PostAsync($"/api/runs/{runId}/cancel", content: null);
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            Assert.Equal("cancelled",
                (await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            released.TrySetResult();
            var run = await WaitForExecutionsTerminalAsync(app.Client, runId);

            Assert.Equal("cancelled", run.GetProperty("status").GetString());
            var executions = run.GetProperty("executions").EnumerateArray().ToList();
            Assert.Equal(2, executions.Count);
            // T-19 refined this step's outcome: the in-flight attempt is aborted via the
            // run's cancellation token, so its partial result is discarded and the row
            // settles as skipped (was: completed-then-committed under T-13).
            Assert.Equal("skipped", executions[0].GetProperty("status").GetString());
            Assert.Equal("skipped", executions[1].GetProperty("status").GetString());

            var types = await ReadEventTypesAsync(runId);
            Assert.DoesNotContain("run.completed", types);
        }
        finally
        {
            released.TrySetResult();
            app.StepExecutor.Inner = new NoOpStepExecutor();
        }
    }

    [Fact]
    public async Task Cancel_CompletedRun_Returns409()
    {
        var planId = await CreateApprovedPlanAsync();
        var runId = await StartRunAsync(planId);
        await WaitForRunStatusAsync(app.Client, runId, "completed");

        var response = await app.Client.PostAsync($"/api/runs/{runId}/cancel", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var (_, error) = await ReadErrorAsync(response);
        Assert.Contains("completed", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cancel_UnknownRun_Returns404()
    {
        var response = await app.Client.PostAsync("/api/runs/nope/cancel", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RunList_FiltersByStatus_AndDetailUnknownReturns404()
    {
        var planId = await CreateApprovedPlanAsync();
        var runId = await StartRunAsync(planId);
        await WaitForRunStatusAsync(app.Client, runId, "completed");

        var all = await app.Client.GetFromJsonAsync<JsonElement>("/api/runs");
        Assert.Contains(runId, all.EnumerateArray().Select(e => e.GetProperty("id").GetString()));

        var completed = await app.Client.GetFromJsonAsync<JsonElement>("/api/runs?status=completed");
        Assert.Contains(runId, completed.EnumerateArray().Select(e => e.GetProperty("id").GetString()));

        var failed = await app.Client.GetFromJsonAsync<JsonElement>("/api/runs?status=failed");
        Assert.DoesNotContain(runId, failed.EnumerateArray().Select(e => e.GetProperty("id").GetString()));

        var badStatus = await app.Client.GetAsync("/api/runs?status=bogus");
        Assert.Equal(HttpStatusCode.BadRequest, badStatus.StatusCode);

        var unknown = await app.Client.GetAsync("/api/runs/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task RestartRecovery_OrphanedRunningRunFails_AndPendingRunIsStillClaimable()
    {
        var planId = await CreateApprovedPlanAsync();
        var orphaned = await RunStore.CreateRunAsync(planId);
        Assert.True(await RunStore.ClaimRunAsync(orphaned.Id)); // left 'running', no live worker holds it
        var pending = await RunStore.CreateRunAsync(planId);

        var fresh = new RunWorker(
            RunStore,
            PlanStore,
            new NoOpStepExecutor(),
            app.Services.GetRequiredService<EventHub>(),
            new RunQueue(),
            NullLogger<RunWorker>.Instance);
        await fresh.StartAsync(CancellationToken.None);
        try
        {
            var recovered = await RunStore.GetRunAsync(orphaned.Id);
            Assert.Equal(RunStatus.Failed, recovered!.Status);
            Assert.Contains("recovered after restart", recovered.Error);

            var recoveredDetail = await GetRunAsync(app.Client, orphaned.Id);
            Assert.Equal("failed", recoveredDetail.GetProperty("status").GetString());
            Assert.Contains("recovered after restart", recoveredDetail.GetProperty("error").GetString()!);

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                var run = await RunStore.GetRunAsync(pending.Id);
                if (run?.Status is RunStatus.Completed) break;
                await Task.Delay(50);
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException("pending run was not claimable after recovery");
            }

            var pendingDetail = await GetRunAsync(app.Client, pending.Id);
            Assert.Equal("completed", pendingDetail.GetProperty("status").GetString());
        }
        finally
        {
            await fresh.StopAsync(CancellationToken.None);
        }
    }
}

/// <summary>Blocks inside ExecuteAsync until released — lets tests cancel a run mid-step deterministically.</summary>
sealed class BlockingStepExecutor(Task release) : IStepExecutor
{
    public async Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
    {
        await release.WaitAsync(cancellationToken);
        return new StepExecutionResult(
            Succeeded: true,
            Output: $"step output: {execution.StepId}",
            PromptTokens: 10,
            CompletionTokens: 5);
    }
}
