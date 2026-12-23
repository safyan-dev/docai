using System.Text.Json;
using DocAI.Monitoring;
using DocAI.Orchestration;

namespace DocAI.UnitTests;

/// <summary>
/// T-18: bounded parallel ready-set execution. Drives StepRunner with a gated fake
/// IStepExecutor (TaskCompletionSource-based, no real-time sleeps) that records entry
/// order, per-step call numbers and observed concurrency. Covers: independent steps
/// running concurrently up to the cap, dependency chains staying strictly sequential,
/// dependents starting only after their dependencies succeeded, the cap holding when
/// more steps are ready than slots, retry composition inside a parallel wave, and
/// fail-fast with earlier successes preserved.
/// </summary>
public sealed class ParallelStepRunnerTests
{
    static PlanStep Step(
        string id,
        PlanAgent agent,
        string instruction,
        IReadOnlyList<string>? dependsOn = null,
        RetryPolicy? retryPolicy = null) =>
        new(Id: id, Agent: agent, Title: id, Instruction: instruction,
            DependsOn: dependsOn ?? [], Tools: [], RetryPolicy: retryPolicy);

    static PlanDocument Plan(params PlanStep[] steps) =>
        new(Goal: "test goal", Steps: [.. steps]);

    static AgentExecutionRecord Execution(string runId, string stepId) =>
        new(0, runId, stepId, PlanAgent.Retriever, stepId, ExecutionStatus.Queued, 1, null, null, null, 0, 0);

    static async Task<List<(string Type, JsonElement Payload)>> ReadEventsAsync(EventHub hub, string runId)
    {
        var events = new List<(string Type, JsonElement Payload)>();
        await foreach (var envelope in hub.SubscribeAsync(runId))
        {
            if (envelope.Type == EventHub.SnapshotComplete) break;
            events.Add((envelope.Type, envelope.Payload));
        }
        return events;
    }

    static async Task<bool> CompletedWithinAsync(Task<bool> runTask)
    {
        try
        {
            return await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    [Fact]
    public async Task ThreeIndependentSteps_CapThree_RunConcurrently_AndComplete()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("a", PlanAgent.Retriever, "retrieve"),
            Step("b", PlanAgent.Analyzer, "analyze"),
            Step("c", PlanAgent.Writer, "write"));
        var run = await runs.CreateRunAsync("plan-1");
        var executor = new GatedStepExecutor();
        var executions = await runs.AddExecutionsAsync(
            new[] { "a", "b", "c" }.Select(id => Execution(run.Id, id)).ToList());
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, maxParallelism: 3);

        var runTask = runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);
        await executor.WaitForEntriesAsync(3);

        // All three ready steps were started before any was released: max observed
        // concurrency is the full cap of 3, and none has completed yet.
        Assert.Equal(3, executor.MaxConcurrent);
        Assert.Equal(["a", "b", "c"], executor.EntryOrder.Order().ToArray());
        Assert.All(await runs.GetExecutionsAsync(run.Id),
            e => Assert.Equal(ExecutionStatus.Running, e.Status));

        executor.ReleaseAll();

        Assert.True(await CompletedWithinAsync(runTask));

        var stored = await runs.GetExecutionsAsync(run.Id);
        Assert.All(stored, e => Assert.Equal(ExecutionStatus.Succeeded, e.Status));
        Assert.All(stored, e => Assert.Equal(1, e.Attempt));
        var finished = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Completed, finished!.Status);

        var events = await ReadEventsAsync(hub, run.Id);
        var types = events.Select(e => e.Type).ToArray();
        Assert.Equal(3, types.Count(t => t == "step.started"));
        Assert.Equal(3, types.Count(t => t == "step.output"));
        Assert.Equal("run.completed", types[^1]);
        Assert.DoesNotContain("run.failed", types);

        // Well-formed per-step lifecycle: each step's own events are started→output.
        foreach (var stepId in new[] { "a", "b", "c" })
            Assert.Equal(["step.started", "step.output"], events
                .Where(e => e.Payload.TryGetProperty("stepId", out var step)
                            && step.GetString() == stepId)
                .Select(e => e.Type).ToArray());

        // run.progress counts completed steps monotonically: values 1,2,3 (completion
        // order within the wave is nondeterministic), each carrying totalSteps.
        var progress = events.Where(e => e.Type == "run.progress")
            .Select(e => e.Payload.GetProperty("completedSteps").GetInt32()).Order().ToArray();
        Assert.Equal([1, 2, 3], progress);
        Assert.All(events.Where(e => e.Type == "run.progress"),
            e => Assert.Equal(3, e.Payload.GetProperty("totalSteps").GetInt32()));
    }

    [Fact]
    public async Task DependencyChain_ExecutesStrictlySequentially_WithNoConcurrency()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("a", PlanAgent.Retriever, "retrieve"),
            Step("b", PlanAgent.Analyzer, "analyze", ["a"]),
            Step("c", PlanAgent.Writer, "write", ["b"]));
        var run = await runs.CreateRunAsync("plan-1");
        var executor = new GatedStepExecutor(gated: false);
        var executions = await runs.AddExecutionsAsync(
            new[] { "a", "b", "c" }.Select(id => Execution(run.Id, id)).ToList());
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, maxParallelism: 3);

        var runTask = runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.True(await CompletedWithinAsync(runTask));
        Assert.Equal(["a", "b", "c"], executor.EntryOrder);
        Assert.Equal(1, executor.MaxConcurrent);

        var finished = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Completed, finished!.Status);
    }

    [Fact]
    public async Task DependentStep_StartsOnlyAfter_ItsDependencySucceeded()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("a", PlanAgent.Retriever, "retrieve"),
            Step("b", PlanAgent.Analyzer, "analyze", ["a"]));
        var run = await runs.CreateRunAsync("plan-1");
        ExecutionStatus? statusOfAWhenBEntered = null;
        var executor = new GatedStepExecutor(async (stepId, _) =>
        {
            if (stepId != "b") return new StepExecutionResult(true, $"step output: {stepId}", PromptTokens: 10, CompletionTokens: 5);
            var stored = await runs.GetExecutionsAsync(run.Id);
            statusOfAWhenBEntered = stored.Single(e => e.StepId == "a").Status;
            return new StepExecutionResult(true, "step output: b", PromptTokens: 10, CompletionTokens: 5);
        });
        var executions = await runs.AddExecutionsAsync([Execution(run.Id, "a"), Execution(run.Id, "b")]);
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, maxParallelism: 3);

        var runTask = runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);
        await executor.WaitForEntriesAsync(1);

        // Only 'a' was started; 'b' (which depends on it) has not been invoked at all
        // while 'a' is still in flight.
        Assert.Equal("a", Assert.Single(executor.EntryOrder));

        executor.ReleaseAll();

        // 'b' joins only after 'a' fully succeeded.
        await executor.WaitForEntriesAsync(2);
        Assert.Equal(["a", "b"], executor.EntryOrder);
        Assert.Equal(1, executor.MaxConcurrent);

        executor.ReleaseAll();

        Assert.True(await CompletedWithinAsync(runTask));
        // 'b' observed the persisted Succeeded status of 'a' when it started.
        Assert.Equal(ExecutionStatus.Succeeded, statusOfAWhenBEntered);

        var finished = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Completed, finished!.Status);
    }

    [Fact]
    public async Task CapTwo_WithFourIndependentSteps_MaxConcurrencyTwo_AllComplete()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("a", PlanAgent.Retriever, "retrieve"),
            Step("b", PlanAgent.Analyzer, "analyze"),
            Step("c", PlanAgent.Writer, "write"),
            Step("d", PlanAgent.Verifier, "verify"));
        var run = await runs.CreateRunAsync("plan-1");
        var executor = new GatedStepExecutor();
        var executions = await runs.AddExecutionsAsync(
            new[] { "a", "b", "c", "d" }.Select(id => Execution(run.Id, id)).ToList());
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, maxParallelism: 2);

        var runTask = runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);
        await executor.WaitForEntriesAsync(2);
        Assert.Equal(2, executor.MaxConcurrent);

        executor.ReleaseAll();
        await executor.WaitForEntriesAsync(4);
        // The next wave of two started only after the first two released their slots.
        Assert.Equal(2, executor.MaxConcurrent);

        executor.ReleaseAll();

        Assert.True(await CompletedWithinAsync(runTask));
        Assert.Equal(["a", "b", "c", "d"], executor.EntryOrder.Order().ToArray());

        var stored = await runs.GetExecutionsAsync(run.Id);
        Assert.All(stored, e => Assert.Equal(ExecutionStatus.Succeeded, e.Status));
        var finished = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Completed, finished!.Status);

        var events = await ReadEventsAsync(hub, run.Id);
        var progress = events.Where(e => e.Type == "run.progress")
            .Select(e => e.Payload.GetProperty("completedSteps").GetInt32()).Order().ToArray();
        Assert.Equal([1, 2, 3, 4], progress);
        Assert.Equal("run.completed", events.Select(e => e.Type).ToArray()[^1]);
    }

    [Fact]
    public async Task RetryInsideParallelWave_SucceedsOnSecondAttempt_OtherStepUnaffected()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("a", PlanAgent.Retriever, "retrieve", retryPolicy: new RetryPolicy(2, 0)),
            Step("b", PlanAgent.Analyzer, "analyze"));
        var run = await runs.CreateRunAsync("plan-1");
        var executor = new GatedStepExecutor((stepId, call) => Task.FromResult(
            stepId == "a" && call == 1
                ? new StepExecutionResult(false, null, "boom")
                : new StepExecutionResult(true, $"step output: {stepId}", PromptTokens: 10, CompletionTokens: 5)));
        var executions = await runs.AddExecutionsAsync([Execution(run.Id, "a"), Execution(run.Id, "b")]);
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, (_, _) => Task.CompletedTask, maxParallelism: 3);

        var runTask = runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        // Wave one: a's first attempt and b's only attempt run concurrently.
        await executor.WaitForEntriesAsync(2);
        executor.ReleaseAll();

        // a's retry (attempt 2) starts after the failed attempt; b is untouched.
        await executor.WaitForEntriesAsync(3);
        executor.ReleaseAll();

        Assert.True(await CompletedWithinAsync(runTask));
        Assert.Equal(["a", "b", "a"], executor.EntryOrder);
        Assert.Equal(2, executor.MaxConcurrent);

        var stored = await runs.GetExecutionsAsync(run.Id);
        var a = stored.Single(e => e.StepId == "a");
        var b = stored.Single(e => e.StepId == "b");
        Assert.Equal(ExecutionStatus.Succeeded, a.Status);
        Assert.Equal(2, a.Attempt);
        Assert.Equal("step output: a", a.Output);
        Assert.Equal(ExecutionStatus.Succeeded, b.Status);
        Assert.Equal(1, b.Attempt);

        var finished = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Completed, finished!.Status);

        var events = await ReadEventsAsync(hub, run.Id);
        var retrying = Assert.Single(events, e => e.Type == "step.retrying").Payload;
        Assert.Equal("a", retrying.GetProperty("stepId").GetString());
        Assert.Equal(2, retrying.GetProperty("attempt").GetInt32());
        Assert.Equal("boom", retrying.GetProperty("error").GetString());
        var progress = events.Where(e => e.Type == "run.progress")
            .Select(e => e.Payload.GetProperty("completedSteps").GetInt32()).Order().ToArray();
        Assert.Equal([1, 2], progress);
        Assert.Equal("run.completed", events.Select(e => e.Type).ToArray()[^1]);
    }

    [Fact]
    public async Task FailureInParallelWave_FailsRun_SkipsRemaining_PreservesWaveSuccesses()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("a", PlanAgent.Retriever, "retrieve"),
            Step("b", PlanAgent.Analyzer, "analyze"),
            Step("c", PlanAgent.Writer, "write", ["a", "b"]));
        var run = await runs.CreateRunAsync("plan-1");
        var executor = new GatedStepExecutor((stepId, _) => Task.FromResult(
            stepId == "a"
                ? new StepExecutionResult(false, null, "boom")
                : new StepExecutionResult(true, $"step output: {stepId}", PromptTokens: 10, CompletionTokens: 5)),
            gated: false);
        var executions = await runs.AddExecutionsAsync(
            new[] { "a", "b", "c" }.Select(id => Execution(run.Id, id)).ToList());
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, maxParallelism: 3);

        var completed = await runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.False(completed);
        Assert.Equal(["a", "b"], executor.EntryOrder.Order().ToArray());

        var failed = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Failed, failed!.Status);
        Assert.Equal("boom", failed.Error);

        var stored = await runs.GetExecutionsAsync(run.Id);
        Assert.Equal(ExecutionStatus.Failed, stored.Single(e => e.StepId == "a").Status);
        Assert.Equal(ExecutionStatus.Succeeded, stored.Single(e => e.StepId == "b").Status);
        Assert.Equal("step output: b", stored.Single(e => e.StepId == "b").Output);
        Assert.Equal(ExecutionStatus.Skipped, stored.Single(e => e.StepId == "c").Status);

        var events = await ReadEventsAsync(hub, run.Id);
        var types = events.Select(e => e.Type).ToArray();
        Assert.DoesNotContain("run.completed", types);
        Assert.DoesNotContain("step.output", events
            .Where(e => e.Payload.TryGetProperty("stepId", out var step) && step.GetString() == "a")
            .Select(e => e.Type));
        var failure = Assert.Single(events, e => e.Type == "run.failed");
        Assert.Equal("boom", failure.Payload.GetProperty("error").GetString());
        Assert.Equal("run.failed", types[^1]);
    }
}

/// <summary>
/// Gated fake executor for deterministic parallel tests: every invocation is parked on
/// its own TaskCompletionSource until <see cref="ReleaseAll"/>, so the test can let a
/// full ready-set enter concurrently before any of it proceeds. Records entry order,
/// per-step call numbers and the max observed concurrent invocations.
/// </summary>
sealed class GatedStepExecutor(Func<string, int, Task<StepExecutionResult>>? script = null, bool gated = true) : IStepExecutor
{
    readonly object gate = new();
    readonly List<TaskCompletionSource> pendingReleases = [];
    readonly List<(int Target, TaskCompletionSource Waiter)> entryWaiters = [];
    int entered;
    int active;
    int maxConcurrent;

    public List<string> EntryOrder { get; } = [];
    public int MaxConcurrent => maxConcurrent;

    /// <summary>Completes when at least <paramref name="count"/> invocations have entered (bounded, no polling).</summary>
    public Task WaitForEntriesAsync(int count)
    {
        lock (gate)
        {
            if (entered >= count) return Task.CompletedTask;
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            entryWaiters.Add((count, waiter));
            return waiter.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    /// <summary>Releases every invocation currently parked in the gate.</summary>
    public void ReleaseAll()
    {
        TaskCompletionSource[] toRelease;
        lock (gate)
        {
            toRelease = [.. pendingReleases];
            pendingReleases.Clear();
        }
        foreach (var tcs in toRelease) tcs.TrySetResult();
    }

    public async Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
    {
        TaskCompletionSource release;
        int call;
        lock (gate)
        {
            call = EntryOrder.Count(id => id == execution.StepId) + 1;
            EntryOrder.Add(execution.StepId);
            entered++;
            release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingReleases.Add(release);
            for (var i = entryWaiters.Count - 1; i >= 0; i--)
            {
                if (entered < entryWaiters[i].Target) continue;
                entryWaiters[i].Waiter.TrySetResult();
                entryWaiters.RemoveAt(i);
            }
        }

        var nowActive = Interlocked.Increment(ref active);
        var prevMax = Volatile.Read(ref maxConcurrent);
        while (nowActive > prevMax &&
               Interlocked.CompareExchange(ref maxConcurrent, nowActive, prevMax) != prevMax)
            prevMax = Volatile.Read(ref maxConcurrent);

        try
        {
            if (gated) await release.Task.WaitAsync(cancellationToken);
            return script is not null
                ? await script(execution.StepId, call)
                : new StepExecutionResult(true, $"step output: {execution.StepId}", PromptTokens: 10, CompletionTokens: 5);
        }
        finally
        {
            Interlocked.Decrement(ref active);
        }
    }
}
