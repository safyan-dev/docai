using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using DocAI.Monitoring;
using DocAI.Orchestration;

namespace DocAI.UnitTests;

/// <summary>
/// T-19: cancel at the step boundary. Cancellation is observed between step attempts and
/// inside the running wave: the in-flight attempt is aborted via a token that fires when
/// the run is cancelled (RunCancellationRegistry — the signal POST /api/runs/{id}/cancel
/// fires), its partial result is discarded and the execution row becomes Skipped; no new
/// step, wave or retry attempt starts; the run stays Cancelled (exactly one CAS
/// transition) with no completed-token write and no run.completed event. An attempt that
/// completes cleanly before the abort signal reaches it still commits its result
/// (cooperative abort). Parallel waves abort identically: every in-wave attempt stops at
/// the boundary, remaining ready-set steps never start.
/// </summary>
public sealed class CancelBoundaryTests
{
    static PlanStep Step(string id, PlanAgent agent, string instruction, IReadOnlyList<string>? dependsOn = null, RetryPolicy? retryPolicy = null) =>
        new(Id: id, Agent: agent, Title: id, Instruction: instruction, DependsOn: dependsOn ?? [], Tools: [], RetryPolicy: retryPolicy);

    static PlanDocument Plan(params PlanStep[] steps) =>
        new(Goal: "test goal", Steps: [.. steps], Deliverable: new PlanDeliverable("deliverable", "report"));

    static async Task<PlanRecord> ApprovedPlanAsync(InMemoryPlanStore store, PlanDocument plan)
    {
        var saved = await store.SaveAsync(plan);
        var approved = await store.UpdateStatusAsync(saved.Id, PlanStatus.Approved, "tester", Now);
        Assert.NotNull(approved);
        return approved;
    }

    static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    static RunWorker Worker(
        IRunStore runs, IPlanStore plans, IStepExecutor executor, EventHub hub, RunQueue queue,
        RunCancellationRegistry? cancellations = null) =>
        new(runs, plans, executor, hub, queue, NullLogger<RunWorker>.Instance, cancellations: cancellations);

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

    static async Task<IReadOnlyList<AgentExecutionRecord>> WaitForExecutionsTerminalAsync(IRunStore store, string runId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var executions = await store.GetExecutionsAsync(runId);
            if (executions.Count > 0 && executions.All(e =>
                    e.Status is ExecutionStatus.Succeeded or ExecutionStatus.Failed or ExecutionStatus.Skipped))
                return executions;
            await Task.Delay(25);
        }
        throw new TimeoutException($"executions of run {runId} did not settle within 10s");
    }

    static async Task WaitForExecutionStatusAsync(IRunStore store, string runId, string stepId, ExecutionStatus status)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var executions = await store.GetExecutionsAsync(runId);
            var match = executions.FirstOrDefault(e => e.StepId == stepId);
            if (match is { Status: var found } && found == status) return;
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
    public async Task Cancel_MidStep_AbortsInFlightStep_NeverStartsFollowingStep_WritesNoTokens()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var cancellations = new RunCancellationRegistry();
        var plan = await ApprovedPlanAsync(plans, Plan(
            Step("s1", PlanAgent.Retriever, "retrieve"),
            Step("s2", PlanAgent.Analyzer, "analyze", ["s1"]),
            Step("s3", PlanAgent.Writer, "write", ["s2"])));
        var run = await runs.CreateRunAsync(plan.Id);

        // s2 parks mid-attempt (token-aware); s1 and (never reached) s3 return immediately.
        var executor = new BoundaryExecutor(
            park: stepId => stepId is "s2",
            script: (stepId, _) => Task.FromResult(new StepExecutionResult(
                Succeeded: true, Output: $"step output: {stepId}", PromptTokens: 10, CompletionTokens: 5)));

        var worker = Worker(runs, plans, executor, hub, queue, cancellations);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            queue.TryEnqueue(run.Id);
            await executor.WhenEnteredAsync("s2");

            // Mimic POST /api/runs/{id}/cancel: the CAS transition, then the abort signal.
            Assert.True(await runs.CancelRunAsync(run.Id));
            cancellations.Cancel(run.Id);

            var executions = await WaitForExecutionsTerminalAsync(runs, run.Id);

            Assert.Equal(RunStatus.Cancelled, (await runs.GetRunAsync(run.Id))!.Status);
            Assert.Equal(ExecutionStatus.Succeeded, StepExecution(executions, "s1").Status);
            Assert.Equal("step output: s1", StepExecution(executions, "s1").Output);
            // The aborted attempt: partial result discarded, row terminal as skipped.
            Assert.Equal(ExecutionStatus.Skipped, StepExecution(executions, "s2").Status);
            Assert.Null(StepExecution(executions, "s2").Output);
            Assert.Equal(1, StepExecution(executions, "s2").Attempt);
            // The following step never started.
            Assert.Equal(ExecutionStatus.Skipped, StepExecution(executions, "s3").Status);
            Assert.Equal(["s1", "s2"], executor.Invocations);

            // No completed-run token write after cancel (earlier step tokens are dropped).
            var cancelled = (await runs.GetRunAsync(run.Id))!;
            Assert.Equal((0, 0), (cancelled.PromptTokens, cancelled.CompletionTokens));

            var types = await ReadEventTypesAsync(hub, run.Id);
            Assert.DoesNotContain("run.completed", types);
            Assert.Equal(1, types.Count(t => t == "step.output")); // s1 only — no output for the aborted s2
            Assert.Equal(1, types.Count(t => t == "run.progress"));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Cancel_DuringParallelWave_AbortsAllInFlightSteps_AndNeverStartsRemainder()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var cancellations = new RunCancellationRegistry();
        var plan = await ApprovedPlanAsync(plans, Plan(
            Step("s1", PlanAgent.Retriever, "collect"),
            Step("s2", PlanAgent.Analyzer, "analyze"),
            Step("s3", PlanAgent.Writer, "write")));
        var run = await runs.CreateRunAsync(plan.Id);

        var executor = new BoundaryExecutor(
            park: _ => true,
            script: (stepId, _) => Task.FromResult(new StepExecutionResult(
                Succeeded: true, Output: $"step output: {stepId}", PromptTokens: 10, CompletionTokens: 5)));

        var worker = Worker(runs, plans, executor, hub, queue, cancellations);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            queue.TryEnqueue(run.Id);
            await executor.WhenCountEnteredAsync(3);

            Assert.True(await runs.CancelRunAsync(run.Id));
            cancellations.Cancel(run.Id);
            executor.ReleaseAll();

            var executions = await WaitForExecutionsTerminalAsync(runs, run.Id);

            Assert.Equal(RunStatus.Cancelled, (await runs.GetRunAsync(run.Id))!.Status);
            Assert.All(executions, e => Assert.Equal(ExecutionStatus.Skipped, e.Status));
            Assert.All(executions, e => Assert.Null(e.Output));
            // Wave starts race, so the invocation set (not order) is asserted here.
            Assert.Equal(["s1", "s2", "s3"], executor.Invocations.Order().ToArray());

            var types = await ReadEventTypesAsync(hub, run.Id);
            Assert.DoesNotContain("run.completed", types);
            Assert.DoesNotContain("step.output", types);
            Assert.DoesNotContain("run.progress", types);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Cancel_DuringBackoff_NoRetryAttemptStarts()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var cancellations = new RunCancellationRegistry();
        var plan = await ApprovedPlanAsync(plans, Plan(
            Step("s1", PlanAgent.Retriever, "retrieve"),
            Step("s2", PlanAgent.Writer, "write", ["s1"], retryPolicy: new RetryPolicy(MaxAttempts: 3, BackoffSeconds: 30))));
        var run = await runs.CreateRunAsync(plan.Id);

        // s2 attempt 1 fails; the retry's backoff parks in real time — cancelled before it elapses.
        var executor = new BoundaryExecutor(
            park: _ => false,
            script: (stepId, priorFailure) => Task.FromResult(
                priorFailure is null && stepId is "s2"
                    ? new StepExecutionResult(Succeeded: false, Output: null, Error: "boom")
                    : new StepExecutionResult(Succeeded: true, Output: $"step output: {stepId}", PromptTokens: 10, CompletionTokens: 5)));

        var worker = Worker(runs, plans, executor, hub, queue, cancellations);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            queue.TryEnqueue(run.Id);
            await executor.WhenEnteredAsync("s2");

            Assert.True(await runs.CancelRunAsync(run.Id));
            cancellations.Cancel(run.Id);

            // The failed attempt persists first; the row settles at Skipped once the
            // cancelled backoff abandons the step.
            await WaitForExecutionStatusAsync(runs, run.Id, "s2", ExecutionStatus.Skipped);
            var executions = await runs.GetExecutionsAsync(run.Id);

            Assert.Equal(RunStatus.Cancelled, (await runs.GetRunAsync(run.Id))!.Status);
            // No second attempt ran; the failed attempt's row settles as skipped.
            Assert.Equal(1, executor.Invocations.Count(stepId => stepId is "s2"));
            Assert.Equal(ExecutionStatus.Skipped, StepExecution(executions, "s2").Status);
            Assert.Equal(ExecutionStatus.Succeeded, StepExecution(executions, "s1").Status);

            var types = await ReadEventTypesAsync(hub, run.Id);
            Assert.Equal(1, types.Count(t => t == "step.retrying"));
            Assert.DoesNotContain("run.completed", types);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Cancel_AfterAttemptCompletesCleanly_CommitsTheResult_ThenHoldsTheBoundary()
    {
        var plans = new InMemoryPlanStore();
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var queue = new RunQueue();
        var plan = await ApprovedPlanAsync(plans, Plan(
            Step("s1", PlanAgent.Retriever, "retrieve"),
            Step("s2", PlanAgent.Writer, "write", ["s1"])));
        var run = await runs.CreateRunAsync(plan.Id);

        // The executor ignores cancellation and completes: a cleanly completed attempt
        // before the abort signal reaches it commits its result (cooperative abort).
        var executor = new BoundaryExecutor(
            park: _ => false,
            script: async (stepId, _) =>
            {
                if (stepId is "s1") Assert.True(await runs.CancelRunAsync(run.Id));
                return new StepExecutionResult(
                    Succeeded: true, Output: $"step output: {stepId}", PromptTokens: 10, CompletionTokens: 5);
            });

        var worker = Worker(runs, plans, executor, hub, queue);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            queue.TryEnqueue(run.Id);
            await WaitForExecutionsTerminalAsync(runs, run.Id);

            var executions = await runs.GetExecutionsAsync(run.Id);
            Assert.Equal(RunStatus.Cancelled, (await runs.GetRunAsync(run.Id))!.Status);
            Assert.Equal(ExecutionStatus.Succeeded, StepExecution(executions, "s1").Status);
            Assert.Equal("step output: s1", StepExecution(executions, "s1").Output);
            // The boundary still holds: the next wave never starts s2.
            Assert.Equal(ExecutionStatus.Skipped, StepExecution(executions, "s2").Status);
            Assert.Equal(["s1"], executor.Invocations);

            var types = await ReadEventTypesAsync(hub, run.Id);
            Assert.DoesNotContain("run.completed", types);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task CancelRun_SecondCancel_IsAStoreNoOp()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");

        Assert.True(await runs.CancelRunAsync(run.Id));
        Assert.False(await runs.CancelRunAsync(run.Id));
        Assert.Equal(RunStatus.Cancelled, (await runs.GetRunAsync(run.Id))!.Status);
    }

    [Fact]
    public void RunCancellationRegistry_FiresRegisteredTokenExactlyOnce_AndIsNoOpForUnknownRuns()
    {
        var registry = new RunCancellationRegistry();
        registry.Cancel("unknown-run"); // no-op, must not throw

        var token = registry.Register("run-1");
        Assert.False(token.IsCancellationRequested);

        registry.Cancel("run-1");
        Assert.True(token.IsCancellationRequested);
        registry.Cancel("run-1"); // idempotent — repeated cancels are no-ops

        registry.Complete("run-1");
    }
}

/// <summary>
/// Gated executor for the cancel-boundary tests: steps chosen by <paramref name="park"/>
/// block on a release gate while honoring the cancellation token (the abort path);
/// every invocation is recorded so tests can prove a step never started.
/// </summary>
sealed class BoundaryExecutor(
    Func<string, bool> park,
    Func<string, StepFailureContext?, Task<StepExecutionResult>> script) : IStepExecutor
{
    readonly ConcurrentDictionary<string, TaskCompletionSource> entered = new(StringComparer.Ordinal);
    readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object invocationLock = new();
    readonly List<string> invocations = [];

    public IReadOnlyList<string> Invocations
    {
        get { lock (invocationLock) return [.. invocations]; }
    }

    public int InvocationCount => Invocations.Count;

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
            await Task.Delay(25);
        }
    }

    public void ReleaseAll() => release.TrySetResult();

    public async Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
    {
        lock (invocationLock) invocations.Add(execution.StepId);
        entered.GetOrAdd(execution.StepId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .TrySetResult();

        if (park(execution.StepId))
            await release.Task.WaitAsync(cancellationToken);

        return await script(execution.StepId, priorFailure);
    }
}
