using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using DocAI.Contracts;
using DocAI.Monitoring;
using DocAI.Orchestration;

namespace DocAI.IntegrationTests;

/// <summary>
/// T-18: end-to-end bounded parallel ready-set execution through the shared app host.
/// A plan of independent steps runs its ready set concurrently (gated fake executor
/// proves max observed concurrency), while a dependent plan stays strictly sequential
/// and event-ordered. No real-time coordination sleeps: the gate synchronizes the
/// concurrent wave deterministically; only run-status polling (established pattern) is used.
/// </summary>
[Collection("Integration")]
public sealed class ParallelRunTests(DocAIApp app) : IAsyncLifetime
{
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

    static readonly string DependentPlanJson = """
        {
          "goal": "analyze then write",
          "steps": [
            { "id": "s1", "agent": "retriever", "title": "collect", "instruction": "collect the context" },
            { "id": "s2", "agent": "analyzer", "title": "analyze", "instruction": "analyze the findings",
              "dependsOn": ["s1"] }
          ]
        }
        """;

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    async Task<string> CreateApprovedPlanAsync(string planJson)
    {
        app.Chat.Inner = new FakeChatClient { Reply = planJson };
        var created = await app.Client.PostAsJsonAsync("/api/tasks", new { task = "fan out", documentIds = new[] { "doc-x" } });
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
    public async Task ThreeIndependentSteps_RunConcurrently_AtTheDefaultCap_AndComplete()
    {
        var planId = await CreateApprovedPlanAsync(IndependentPlanJson);
        var gate = new ConcurrentGateStepExecutor(targetConcurrent: 3);
        app.StepExecutor.Inner = gate;

        var runId = await StartRunAsync(planId);
        await gate.WhenActiveReachedAsync();

        // All three independent steps are executing at once before any is released.
        Assert.Equal(3, gate.MaxActive);

        gate.ReleaseAll();
        var run = await WaitForRunStatusAsync(app.Client, runId, "completed");

        Assert.Null(run.GetProperty("error").GetString());
        var executions = run.GetProperty("executions").EnumerateArray().ToList();
        Assert.Equal(["s1", "s2", "s3"], executions.Select(e => e.GetProperty("stepId").GetString()).ToArray());
        Assert.All(executions, e =>
        {
            Assert.Equal("succeeded", e.GetProperty("status").GetString());
            Assert.Equal(1, e.GetProperty("attempt").GetInt32());
        });

        var events = await ReadEventsAsync(runId);
        var progress = events.Where(e => e.Type == "run.progress")
            .Select(e => e.Payload.GetProperty("completedSteps").GetInt32()).Order().ToArray();
        Assert.Equal([1, 2, 3], progress);
        Assert.All(events.Where(e => e.Type == "run.progress"),
            e => Assert.Equal(3, e.Payload.GetProperty("totalSteps").GetInt32()));
        var types = events.Select(e => e.Type).ToArray();
        Assert.Equal(3, types.Count(t => t == "step.started"));
        Assert.Equal(3, types.Count(t => t == "step.output"));
        // The T-20 deliverable event is published asynchronously after run.completed and
        // may land inside this read window; assert the run's own event sequence.
        var end = Array.IndexOf(types, "run.completed");
        Assert.True(end >= 0, "run.completed not found");
        Assert.DoesNotContain("run.failed", types[..(end + 1)]);
    }

    [Fact]
    public async Task DependentSteps_ExecuteStrictlySequentially_WithOrderedEvents()
    {
        var planId = await CreateApprovedPlanAsync(DependentPlanJson);
        var gate = new DependentGateStepExecutor();
        app.StepExecutor.Inner = gate;

        var runId = await StartRunAsync(planId);

        // The first step is executing; the dependent step has not been invoked.
        await gate.WhenFirstEnteredAsync();
        Assert.Equal("s1", Assert.Single(gate.EntryOrder));

        gate.ReleaseFirst();
        var run = await WaitForRunStatusAsync(app.Client, runId, "completed");

        Assert.Null(run.GetProperty("error").GetString());
        var executions = run.GetProperty("executions").EnumerateArray().ToList();
        Assert.All(executions, e => Assert.Equal("succeeded", e.GetProperty("status").GetString()));
        Assert.Equal(["s1", "s2"], gate.EntryOrder);
        Assert.Equal(1, gate.MaxActive);

        // The dependent step never starts before its dependency succeeded: the run's own
        // event sequence stays strictly ordered (deliverable lands after run.completed).
        var types = await ReadEventTypesUntilAsync(runId, "run.completed");
        Assert.Equal(
        [
            "run.started",
            "step.started", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "run.completed",
        ], types);
        var progress = (await ReadEventsAsync(runId)).Where(e => e.Type == "run.progress")
            .Select(e => e.Payload.GetProperty("completedSteps").GetInt32()).Order().ToArray();
        Assert.Equal([1, 2], progress);
    }

    async Task<List<string>> ReadEventTypesUntilAsync(string runId, string lastType)
    {
        var events = await ReadEventsAsync(runId);
        var types = events.Select(e => e.Type).ToList();
        var end = types.IndexOf(lastType);
        Assert.True(end >= 0, $"event {lastType} not found in run {runId}");
        return types.Take(end + 1).ToList();
    }

    /// <summary>
    /// Parks every invocation until the test observes <paramref name="targetConcurrent"/>
    /// concurrent executions and releases them all; records max observed concurrency.
    /// </summary>
    sealed class ConcurrentGateStepExecutor(int targetConcurrent) : IStepExecutor
    {
        readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int active;
        int maxActive;

        public int MaxActive => maxActive;
        public Task WhenActiveReachedAsync() => reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public void ReleaseAll() => release.TrySetResult();

        public async Task<StepExecutionResult> ExecuteAsync(
            PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
        {
            var nowActive = Interlocked.Increment(ref active);
            var prevMax = Volatile.Read(ref maxActive);
            while (nowActive > prevMax &&
                   Interlocked.CompareExchange(ref maxActive, nowActive, prevMax) != prevMax)
                prevMax = Volatile.Read(ref maxActive);
            if (nowActive >= targetConcurrent) reached.TrySetResult();

            try
            {
                await release.Task.WaitAsync(cancellationToken);
                return new StepExecutionResult(
                    Succeeded: true,
                    Output: $"step output: {execution.StepId}",
                    PromptTokens: 10,
                    CompletionTokens: 5);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }
    }

    /// <summary>Parks the first invocation until released; records entry order and concurrency.</summary>
    sealed class DependentGateStepExecutor : IStepExecutor
    {
        readonly object gate = new();
        readonly TaskCompletionSource firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int active;
        int maxActive;

        public List<string> EntryOrder { get; } = [];
        public int MaxActive => maxActive;

        public Task WhenFirstEnteredAsync() => firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public void ReleaseFirst() => releaseFirst.TrySetResult();

        public async Task<StepExecutionResult> ExecuteAsync(
            PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
        {
            bool isFirst;
            lock (gate)
            {
                EntryOrder.Add(execution.StepId);
                isFirst = EntryOrder.Count == 1;
                if (isFirst) firstEntered.TrySetResult();
            }

            var nowActive = Interlocked.Increment(ref active);
            var prevMax = Volatile.Read(ref maxActive);
            while (nowActive > prevMax &&
                   Interlocked.CompareExchange(ref maxActive, nowActive, prevMax) != prevMax)
                prevMax = Volatile.Read(ref maxActive);

            try
            {
                if (isFirst) await releaseFirst.Task.WaitAsync(cancellationToken);
                return new StepExecutionResult(
                    Succeeded: true,
                    Output: $"step output: {execution.StepId}",
                    PromptTokens: 10,
                    CompletionTokens: 5);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }
    }
}
