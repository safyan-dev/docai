using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using DocAI.Contracts;
using DocAI.Monitoring;
using DocAI.Orchestration;

namespace DocAI.IntegrationTests;

/// <summary>
/// T-19: end-to-end cancel at the step boundary through the shared app host —
/// POST /api/runs/{id}/cancel while a step attempt is parked in-flight (gated fake
/// executor). The cancel endpoint transitions the run (CAS) and fires the per-run abort
/// signal; the in-flight attempt aborts at the boundary, its partial result is discarded
/// (row skipped, matching T-13's SkipQueuedExecutionsAsync terminal set), later steps
/// never start, no deliverable is produced, and a single run.cancelled event is
/// published. A second cancel keeps T-13's 409-conflict semantics. No sleeps: the gate
/// synchronizes the parked attempt; only run-status polling (established pattern) is used.
/// </summary>
[Collection("Integration")]
public sealed class CancelBoundaryRunTests(DocAIApp app) : IAsyncLifetime
{
    static readonly string ChainedPlanJson = """
        {
          "goal": "three chained steps",
          "steps": [
            { "id": "s1", "agent": "retriever", "title": "collect", "instruction": "collect the context" },
            { "id": "s2", "agent": "analyzer", "title": "analyze", "instruction": "analyze the findings",
              "dependsOn": ["s1"] },
            { "id": "s3", "agent": "writer", "title": "write", "instruction": "write the report",
              "dependsOn": ["s2"] }
          ]
        }
        """;

    static readonly string IndependentPlanJson = """
        {
          "goal": "fan out the analysis",
          "steps": [
            { "id": "s1", "agent": "retriever", "title": "collect", "instruction": "collect the context" },
            { "id": "s2", "agent": "analyzer", "title": "analyze", "instruction": "analyze the findings" },
            { "id": "s3", "agent": "writer", "title": "write", "instruction": "write the report" }
          ]
        }
        """;

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    async Task<string> CreateApprovedPlanAsync(string planJson)
    {
        app.Chat.Inner = new FakeChatClient { Reply = planJson };
        var created = await app.Client.PostAsJsonAsync("/api/tasks", new { task = "delegate it", documentIds = new[] { "doc-x" } });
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

    async Task<List<EventEnvelope>> ReadEventsAsync(string runId)
    {
        var hub = app.Services.GetRequiredService<EventHub>();
        var events = new List<EventEnvelope>();
        await foreach (var envelope in hub.SubscribeAsync(runId))
        {
            if (envelope.Type == EventHub.SnapshotComplete) break;
            events.Add(envelope);
        }
        return events;
    }

    [Fact]
    public async Task Cancel_MidStep_CancelsAtBoundary_PreservesEarlierOutputs_PublishesRunCancelledOnce()
    {
        var gate = new BoundaryGateStepExecutor(park: stepId => stepId is "s2");
        app.StepExecutor.Inner = gate;
        try
        {
            var planId = await CreateApprovedPlanAsync(ChainedPlanJson);
            var runId = await StartRunAsync(planId);
            await gate.WhenEnteredAsync("s2");

            var cancel = await app.Client.PostAsync($"/api/runs/{runId}/cancel", content: null);
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            Assert.Equal("cancelled",
                (await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

            // Idempotency: the endpoint keeps T-13's conflict semantics — a second cancel
            // (and any cancel of a terminal run) is rejected with 409, so run.cancelled is
            // published exactly once per run.
            var second = await app.Client.PostAsync($"/api/runs/{runId}/cancel", content: null);
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

            var run = await WaitForExecutionsTerminalAsync(app.Client, runId);
            Assert.Equal("cancelled", run.GetProperty("status").GetString());
            // No completed-run token write after cancel.
            Assert.Equal(0, run.GetProperty("promptTokens").GetInt32());

            // Earlier succeeded outputs are preserved and inspectable.
            var executions = run.GetProperty("executions").EnumerateArray().ToList();
            Assert.Equal(3, executions.Count);
            Assert.Equal("succeeded", executions[0].GetProperty("status").GetString());
            Assert.Equal("step output: s1", executions[0].GetProperty("output").GetString());
            // The aborted in-flight attempt: discarded partial result, terminal row.
            Assert.Equal("skipped", executions[1].GetProperty("status").GetString());
            Assert.Null(executions[1].GetProperty("output").GetString());
            Assert.Equal(1, executions[1].GetProperty("attempt").GetInt32());
            // The following step never started.
            Assert.Equal("skipped", executions[2].GetProperty("status").GetString());
            Assert.Equal(["s1", "s2"], gate.Invocations);

            // No deliverable is produced for a cancelled run.
            Assert.Equal(HttpStatusCode.NotFound,
                (await app.Client.GetAsync($"/api/runs/{runId}/deliverable")).StatusCode);

            var types = (await ReadEventsAsync(runId)).Select(e => e.Type).ToArray();
            Assert.Equal(1, types.Count(t => t == "run.cancelled"));
            Assert.DoesNotContain("run.completed", types);
            Assert.Equal(1, types.Count(t => t == "step.output"));
            Assert.Equal(
                [
                "run.started",
                "step.started", "step.output", "run.progress",
                "step.started",
                "run.cancelled",
            ], types);
        }
        finally
        {
            gate.ReleaseAll();
        }
    }

    [Fact]
    public async Task Cancel_DuringParallelWave_StopsAllInFlightAttempts_AtTheBoundary()
    {
        var gate = new BoundaryGateStepExecutor(park: _ => true);
        app.StepExecutor.Inner = gate;
        try
        {
            var planId = await CreateApprovedPlanAsync(IndependentPlanJson);
            var runId = await StartRunAsync(planId);
            await gate.WhenCountEnteredAsync(3);

            var cancel = await app.Client.PostAsync($"/api/runs/{runId}/cancel", content: null);
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

            var run = await WaitForExecutionsTerminalAsync(app.Client, runId);
            Assert.Equal("cancelled", run.GetProperty("status").GetString());

            var executions = run.GetProperty("executions").EnumerateArray().ToList();
            Assert.Equal(3, executions.Count);
            Assert.All(executions, e => Assert.Equal("skipped", e.GetProperty("status").GetString()));
            Assert.All(executions, e => Assert.Null(e.GetProperty("output").GetString()));
            Assert.Equal(3, gate.Invocations.Count);

            var types = (await ReadEventsAsync(runId)).Select(e => e.Type).ToArray();
            Assert.Equal(1, types.Count(t => t == "run.cancelled"));
            Assert.DoesNotContain("run.completed", types);
            Assert.DoesNotContain("step.output", types);
            Assert.Equal(HttpStatusCode.NotFound,
                (await app.Client.GetAsync($"/api/runs/{runId}/deliverable")).StatusCode);
        }
        finally
        {
            gate.ReleaseAll();
        }
    }
}

/// <summary>
/// Gated executor: steps chosen by the park predicate block on a release gate that
/// honors the cancellation token (so the endpoint's abort signal cancels the parked
/// attempt deterministically); every invocation is recorded so tests can prove a step
/// never started.
/// </summary>
sealed class BoundaryGateStepExecutor(Func<string, bool> park) : IStepExecutor
{
    readonly ConcurrentDictionary<string, TaskCompletionSource> entered = new(StringComparer.Ordinal);
    readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object invocationLock = new();
    readonly List<string> invocations = [];

    public IReadOnlyList<string> Invocations
    {
        get { lock (invocationLock) return [.. invocations]; }
    }

    public Task WhenEnteredAsync(string stepId) =>
        entered.GetOrAdd(stepId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .Task.WaitAsync(TimeSpan.FromSeconds(10));

    public async Task WhenCountEnteredAsync(int count)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (invocations.Count < count)
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"executor reached only {invocations.Count} of {count} invocations within 10s");
            await Task.Delay(50);
        }
    }

    public void ReleaseAll() => release.TrySetResult();

    public async Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
    {
        lock (invocationLock) invocations.Add(execution.StepId);
        entered.GetOrAdd(execution.StepId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .TrySetResult();

        // Parked steps abort through the cancellation token when the run is cancelled;
        // released steps return success (the abort may beat the release either way).
        if (park(execution.StepId))
            await release.Task.WaitAsync(cancellationToken);

        return new StepExecutionResult(
            Succeeded: true,
            Output: $"step output: {execution.StepId}",
            PromptTokens: 10,
            CompletionTokens: 5);
    }
}
