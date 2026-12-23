using Microsoft.Extensions.Logging.Abstractions;
using RagLab.Monitoring;
using RagLab.Orchestration;

namespace RagLab.UnitTests;

/// <summary>
/// T-13: run lifecycle and background worker behavior, exercised against in-memory
/// fakes (no HTTP, no database): claim -> running -> step executions -> completed,
/// failure and cancellation paths, double-claim protection, and restart recovery.
/// The Postgres-backed claim CAS itself is re-verified in the integration suite.
/// </summary>
public sealed class RunLifecycleTests
{
    static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    static PlanStep Step(string id, PlanAgent agent, string instruction, IReadOnlyList<string>? dependsOn = null) =>
        new(Id: id, Agent: agent, Title: id, Instruction: instruction, DependsOn: dependsOn ?? [], Tools: []);

    static PlanDocument Plan(params PlanStep[] steps) =>
        new(Goal: "test goal", Steps: [.. steps], Deliverable: new PlanDeliverable("deliverable", "report"));

    static async Task<PlanRecord> ApprovedPlanAsync(InMemoryPlanStore store, PlanDocument plan)
    {
        var saved = await store.SaveAsync(plan);
        var approved = await store.UpdateStatusAsync(saved.Id, PlanStatus.Approved, "tester", Now);
        Assert.NotNull(approved);
        return approved;
    }

    static RunWorker Worker(IRunStore runs, IPlanStore plans, IStepExecutor executor, EventHub hub, RunQueue queue) =>
        new(runs, plans, executor, hub, queue, NullLogger<RunWorker>.Instance);

    static async Task<RunRecord> WaitForStatusAsync(IRunStore store, string runId, RunStatus status)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var run = await store.GetRunAsync(runId);
            if (run?.Status == status) return run;
            await Task.Delay(25);
        }
        throw new TimeoutException($"run {runId} did not reach {status} within 10s");
    }

    static async Task<AgentExecutionRecord> WaitForExecutionStatusAsync(
        IRunStore store, string runId, string stepId, ExecutionStatus status)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var executions = await store.GetExecutionsAsync(runId);
            var match = executions.FirstOrDefault(e => e.StepId == stepId);
            if (match is { Status: var found } && found == status) return match;
            await Task.Delay(25);
        }
        throw new TimeoutException($"execution {stepId} of run {runId} did not reach {status} within 10s");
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

    static AgentExecutionRecord StepExecution(IReadOnlyList<AgentExecutionRecord> executions, string stepId) =>
        executions.Single(e => e.StepId == stepId);

    [Fact]
    public async Task Worker_CompletesPendingRun_WithCannedStepOutputs()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var plan = await ApprovedPlanAsync(plans, Plan(
            Step("s1", PlanAgent.Retriever, "retrieve context"),
            Step("s2", PlanAgent.Writer, "write summary", ["s1"])));
        var run = await runs.CreateRunAsync(plan.Id);

        var worker = Worker(runs, plans, new NoOpStepExecutor(), hub, queue);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(queue.TryEnqueue(run.Id));
            var finished = await WaitForStatusAsync(runs, run.Id, RunStatus.Completed);

            Assert.Equal(RunStatus.Completed, finished.Status);
            Assert.Null(finished.Error);
            Assert.NotNull(finished.StartedAtUtc);
            Assert.NotNull(finished.FinishedAtUtc);
            Assert.Equal(20, finished.PromptTokens);
            Assert.Equal(10, finished.CompletionTokens);

            var executions = await runs.GetExecutionsAsync(run.Id);
            Assert.Equal(["s1", "s2"], executions.Select(e => e.StepId).ToArray());
            Assert.All(executions, e => Assert.Equal(ExecutionStatus.Succeeded, e.Status));
            Assert.All(executions, e => Assert.Equal(1, e.Attempt));
            Assert.All(executions, e => Assert.Equal((10, 5), (e.PromptTokens, e.CompletionTokens)));
            Assert.Equal(["step output: s1", "step output: s2"], executions.Select(e => e.Output).ToArray());

            var types = await ReadEventTypesAsync(hub, run.Id);
            Assert.Equal(
            [
                "run.started",
                "step.started", "step.output", "run.progress",
                "step.started", "step.output", "run.progress",
                "run.completed",
            ], types);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Worker_StepFailure_FailsRun_AndSkipsRemainingSteps()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var plan = await ApprovedPlanAsync(plans, Plan(
            Step("s1", PlanAgent.Retriever, "retrieve"),
            Step("s2", PlanAgent.Analyzer, "analyze", ["s1"]),
            Step("s3", PlanAgent.Writer, "write", ["s2"])));
        var run = await runs.CreateRunAsync(plan.Id);

        var executor = new ScriptedStepExecutor((_, execution) => Task.FromResult(
            execution.StepId == "s2"
                ? new StepExecutionResult(false, null, "boom")
                : new StepExecutionResult(Succeeded: true, Output: $"step output: {execution.StepId}",
                    PromptTokens: 10, CompletionTokens: 5)));

        var worker = Worker(runs, plans, executor, hub, queue);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            queue.TryEnqueue(run.Id);
            var failed = await WaitForStatusAsync(runs, run.Id, RunStatus.Failed);

            Assert.Equal("boom", failed.Error);
            Assert.Equal(["s1", "s2"], executor.ExecutedSteps);

            var executions = await runs.GetExecutionsAsync(run.Id);
            Assert.Equal(ExecutionStatus.Succeeded, StepExecution(executions, "s1").Status);
            Assert.Equal(ExecutionStatus.Failed, StepExecution(executions, "s2").Status);
            Assert.Equal(ExecutionStatus.Skipped, StepExecution(executions, "s3").Status);

            var types = await ReadEventTypesAsync(hub, run.Id);
            Assert.Equal(
            [
                "run.started",
                "step.started", "step.output", "run.progress",
                "step.started",
                "run.failed",
            ], types);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Worker_StopsClaimingSteps_WhenRunIsCancelledMidway()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var plan = await ApprovedPlanAsync(plans, Plan(
            Step("s1", PlanAgent.Retriever, "retrieve"),
            Step("s2", PlanAgent.Writer, "write", ["s1"])));
        var run = await runs.CreateRunAsync(plan.Id);

        var executor = new ScriptedStepExecutor(async (_, execution) =>
        {
            if (execution.StepId != "s1")
                return new StepExecutionResult(Succeeded: true, Output: $"step output: {execution.StepId}",
                    PromptTokens: 10, CompletionTokens: 5);

            Assert.True(await runs.CancelRunAsync(run.Id));
            return new StepExecutionResult(Succeeded: true, Output: "did step one",
                PromptTokens: 10, CompletionTokens: 5);
        });

        var worker = Worker(runs, plans, executor, hub, queue);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            queue.TryEnqueue(run.Id);
            await WaitForExecutionStatusAsync(runs, run.Id, "s2", ExecutionStatus.Skipped);

            Assert.Equal(["s1"], executor.ExecutedSteps);
            Assert.Equal(RunStatus.Cancelled, (await runs.GetRunAsync(run.Id))!.Status);

            var executions = await runs.GetExecutionsAsync(run.Id);
            Assert.Equal(ExecutionStatus.Succeeded, StepExecution(executions, "s1").Status);
            Assert.Equal(ExecutionStatus.Skipped, StepExecution(executions, "s2").Status);

            var types = await ReadEventTypesAsync(hub, run.Id);
            Assert.Equal(["run.started", "step.started", "step.output", "run.progress"], types);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Worker_IgnoresRun_ThatIsAlreadyTerminal()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var plan = await ApprovedPlanAsync(plans, Plan(Step("s1", PlanAgent.Retriever, "retrieve")));
        var run = await runs.CreateRunAsync(plan.Id);
        Assert.True(await runs.CancelRunAsync(run.Id));

        var worker = Worker(runs, plans, new NoOpStepExecutor(), hub, queue);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            queue.TryEnqueue(run.Id);
            await Task.Delay(400);

            var current = await runs.GetRunAsync(run.Id);
            Assert.Equal(RunStatus.Cancelled, current!.Status);
            Assert.Empty(await runs.GetExecutionsAsync(run.Id));
            Assert.Empty(await ReadEventTypesAsync(hub, run.Id));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task CancelRun_PendingRun_TransitionsToCancelled_AndCannotBeClaimed()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");

        Assert.True(await runs.CancelRunAsync(run.Id));

        var cancelled = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Cancelled, cancelled!.Status);
        Assert.NotNull(cancelled.FinishedAtUtc);
        Assert.False(await runs.ClaimRunAsync(run.Id));
    }

    [Fact]
    public async Task CancelRun_TerminalRun_IsRejected()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");
        Assert.True(await runs.ClaimRunAsync(run.Id));
        Assert.True(await runs.CompleteRunAsync(run.Id, 1, 2));

        Assert.False(await runs.CancelRunAsync(run.Id));
        Assert.Equal(RunStatus.Completed, (await runs.GetRunAsync(run.Id))!.Status);
    }

    [Fact]
    public async Task ClaimRun_DoubleClaim_OnlyFirstSucceeds()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");

        Assert.True(await runs.ClaimRunAsync(run.Id));
        Assert.False(await runs.ClaimRunAsync(run.Id));

        var claimed = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Running, claimed!.Status);
        Assert.NotNull(claimed.StartedAtUtc);
    }

    [Fact]
    public async Task Worker_StartAsync_RecoversOrphanedRunningRun_AndKeepsPendingClaimable()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var plan = await ApprovedPlanAsync(plans, Plan(Step("s1", PlanAgent.Retriever, "retrieve")));

        var orphaned = await runs.CreateRunAsync(plan.Id);
        Assert.True(await runs.ClaimRunAsync(orphaned.Id));
        var pending = await runs.CreateRunAsync(plan.Id);

        // A fresh worker over the same store: exactly what a restarted process does.
        var fresh = Worker(runs, plans, new NoOpStepExecutor(), hub, queue);
        await fresh.StartAsync(CancellationToken.None);
        try
        {
            var recovered = await runs.GetRunAsync(orphaned.Id);
            Assert.Equal(RunStatus.Failed, recovered!.Status);
            Assert.Contains("recovered after restart", recovered.Error);

            var done = await WaitForStatusAsync(runs, pending.Id, RunStatus.Completed);
            Assert.Equal(RunStatus.Completed, done.Status);
        }
        finally
        {
            await fresh.StopAsync(CancellationToken.None);
        }
    }
}

/// <summary>In-memory IRunStore fake mirroring the DbRunStore's optimistic-CAS semantics.</summary>
sealed class FakeRunStore : IRunStore
{
    readonly object gate = new();
    readonly Dictionary<string, RunRecord> runs = [];
    readonly Dictionary<long, AgentExecutionRecord> executions = [];
    long nextExecutionId;

    public Task<RunRecord> CreateRunAsync(string planId, CancellationToken cancellationToken = default)
    {
        var run = new RunRecord(
            Id: Guid.NewGuid().ToString("N"),
            PlanId: planId,
            Status: RunStatus.Pending,
            Error: null,
            StartedAtUtc: null,
            FinishedAtUtc: null,
            PromptTokens: 0,
            CompletionTokens: 0,
            CreatedAtUtc: DateTimeOffset.UtcNow);
        lock (gate) runs[run.Id] = run;
        return Task.FromResult(run);
    }

    public Task<RunRecord?> GetRunAsync(string id, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            runs.TryGetValue(id, out var run);
            return Task.FromResult(run);
        }
    }

    public Task<IReadOnlyList<RunRecord>> ListRunsAsync(RunStatus? status = null, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            IReadOnlyList<RunRecord> result = [.. runs.Values
                .Where(r => status is null || r.Status == status)
                .OrderBy(r => r.CreatedAtUtc)];
            return Task.FromResult(result);
        }
    }

    public Task<bool> ClaimRunAsync(string id, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            return Task.FromResult(Transition(id, RunStatus.Pending, run => run with
            {
                Status = RunStatus.Running,
                StartedAtUtc = DateTimeOffset.UtcNow,
            }));
        }
    }

    public Task<bool> CancelRunAsync(string id, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (!runs.TryGetValue(id, out var run) ||
                run.Status is not (RunStatus.Pending or RunStatus.Running))
                return Task.FromResult(false);

            runs[id] = run with { Status = RunStatus.Cancelled, FinishedAtUtc = DateTimeOffset.UtcNow };
            return Task.FromResult(true);
        }
    }

    public Task<bool> FailRunAsync(string id, string error, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (!runs.TryGetValue(id, out var run) ||
                run.Status is not (RunStatus.Pending or RunStatus.Running))
                return Task.FromResult(false);

            runs[id] = run with { Status = RunStatus.Failed, Error = error, FinishedAtUtc = DateTimeOffset.UtcNow };
            return Task.FromResult(true);
        }
    }

    public Task<bool> CompleteRunAsync(string id, int promptTokens, int completionTokens, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (!runs.TryGetValue(id, out var run) || run.Status is not RunStatus.Running)
                return Task.FromResult(false);

            runs[id] = run with
            {
                Status = RunStatus.Completed,
                PromptTokens = promptTokens,
                CompletionTokens = completionTokens,
                FinishedAtUtc = DateTimeOffset.UtcNow,
            };
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<AgentExecutionRecord>> AddExecutionsAsync(IReadOnlyList<AgentExecutionRecord> list, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            List<AgentExecutionRecord> stored = [];
            foreach (var record in list)
            {
                var id = ++nextExecutionId;
                var storedRecord = record with { Id = id };
                executions[id] = storedRecord;
                stored.Add(storedRecord);
            }
            return Task.FromResult<IReadOnlyList<AgentExecutionRecord>>(stored);
        }
    }

    public Task<bool> StartExecutionAsync(long id, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (!executions.TryGetValue(id, out var execution) || execution.Status is not ExecutionStatus.Queued)
                return Task.FromResult(false);

            executions[id] = execution with { Status = ExecutionStatus.Running, StartedAtUtc = DateTimeOffset.UtcNow };
            return Task.FromResult(true);
        }
    }

    public Task<bool> BeginExecutionAttemptAsync(long id, int attempt, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (!executions.TryGetValue(id, out var execution) ||
                execution.Status is not (ExecutionStatus.Queued or ExecutionStatus.Failed))
                return Task.FromResult(false);

            executions[id] = execution with
            {
                Status = ExecutionStatus.Running,
                Attempt = attempt,
                StartedAtUtc = DateTimeOffset.UtcNow,
            };
            return Task.FromResult(true);
        }
    }

    public Task<bool> CompleteExecutionAsync(
        long id, ExecutionStatus status, string? output, int promptTokens, int completionTokens,
        CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (!executions.TryGetValue(id, out var execution))
                return Task.FromResult(false);

            executions[id] = execution with
            {
                Status = status,
                Output = output,
                PromptTokens = promptTokens,
                CompletionTokens = completionTokens,
                FinishedAtUtc = DateTimeOffset.UtcNow,
            };
            return Task.FromResult(true);
        }
    }

    public Task SkipQueuedExecutionsAsync(string runId, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            foreach (var (id, execution) in executions)
            {
                if (execution.RunId == runId && execution.Status is ExecutionStatus.Queued)
                    executions[id] = execution with
                    {
                        Status = ExecutionStatus.Skipped,
                        FinishedAtUtc = DateTimeOffset.UtcNow,
                    };
            }
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AgentExecutionRecord>> GetExecutionsAsync(string runId, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            IReadOnlyList<AgentExecutionRecord> result = [.. executions.Values
                .Where(e => e.RunId == runId)
                .OrderBy(e => e.Id)];
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<string>> RecoverOrphanedRunningAsync(string error, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            var ids = runs.Values.Where(r => r.Status is RunStatus.Running).Select(r => r.Id).ToList();
            foreach (var id in ids)
                runs[id] = runs[id] with { Status = RunStatus.Failed, Error = error, FinishedAtUtc = DateTimeOffset.UtcNow };
            return Task.FromResult<IReadOnlyList<string>>(ids);
        }
    }

    bool Transition(string id, RunStatus required, Func<RunRecord, RunRecord> update)
    {
        if (!runs.TryGetValue(id, out var run) || run.Status != required) return false;
        runs[id] = update(run);
        return true;
    }
}

/// <summary>Deterministic scripted executor; records every executed step id.</summary>
sealed class ScriptedStepExecutor(Func<PlanStep, AgentExecutionRecord, Task<StepExecutionResult>> script) : IStepExecutor
{
    public List<string> ExecutedSteps { get; } = [];

    public async Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
    {
        ExecutedSteps.Add(execution.StepId);
        return await script(step, execution);
    }
}
