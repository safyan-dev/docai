using System.Text.Json;
using RagLab.Monitoring;
using RagLab.Orchestration;

namespace RagLab.UnitTests;

/// <summary>
/// T-17: retry policy for failed steps, driven directly through StepRunner with a
/// scripted IStepExecutor fake that fails N times then succeeds. Covers: retry-then-
/// succeed (step.retrying, single step.output, Attempt=2, progress counts steps), the
/// prior failure context fed into the retry invocation, exhausted attempts (run fails
/// with the LAST error, exactly one run.failed, queued steps skipped), the T-16
/// MaxAttempts=1 default behavior, and backoff delay honoring.
/// </summary>
public sealed class RetryPolicyTests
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
        var events = new List<(string, JsonElement)>();
        await foreach (var envelope in hub.SubscribeAsync(runId))
        {
            if (envelope.Type == EventHub.SnapshotComplete) break;
            events.Add((envelope.Type, envelope.Payload));
        }
        return events;
    }

    [Fact]
    public async Task StepRunner_RetriesFailedStep_SucceedsOnSecondAttempt_PublishesRetryingAndSingleOutput()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("s1", PlanAgent.Retriever, "retrieve", retryPolicy: new RetryPolicy(2, 0)),
            Step("s2", PlanAgent.Analyzer, "analyze", ["s1"]));
        var run = await runs.CreateRunAsync("plan-1");

        // Script: first s1 invocation fails, the retry succeeds.
        var s1Calls = 0;
        var executor = new RetryScriptedExecutor((_, execution, _) =>
        {
            if (execution.StepId != "s1")
                return Task.FromResult(new StepExecutionResult(true, "step output: s2", PromptTokens: 10, CompletionTokens: 5));
            return Task.FromResult(++s1Calls == 1
                ? new StepExecutionResult(false, null, "boom")
                : new StepExecutionResult(true, "recovered output", PromptTokens: 7, CompletionTokens: 3));
        });

        var executions = await runs.AddExecutionsAsync([Execution(run.Id, "s1"), Execution(run.Id, "s2")]);
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, (_, _) => Task.CompletedTask);

        var completed = await runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.True(completed);

        var stored = await runs.GetExecutionsAsync(run.Id);
        var s1 = stored.Single(e => e.StepId == "s1");
        var s2 = stored.Single(e => e.StepId == "s2");
        Assert.Equal(ExecutionStatus.Succeeded, s1.Status);
        Assert.Equal(2, s1.Attempt);
        Assert.Equal("recovered output", s1.Output);
        Assert.Equal(ExecutionStatus.Succeeded, s2.Status);
        Assert.Equal(1, s2.Attempt);

        var finished = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Completed, finished!.Status);
        // Token usage: the final attempt's usage only — failed attempts contribute none.
        Assert.Equal((17, 8), (finished.PromptTokens, finished.CompletionTokens));

        var events = await ReadEventsAsync(hub, run.Id);
        Assert.Equal(
        [
            "step.started", "step.retrying", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "run.completed",
        ], events.Select(e => e.Type).ToArray());

        var retrying = Assert.Single(events, e => e.Type == "step.retrying").Payload;
        Assert.Equal("s1", retrying.GetProperty("stepId").GetString());
        Assert.Equal(2, retrying.GetProperty("attempt").GetInt32());
        Assert.Equal("boom", retrying.GetProperty("error").GetString());

        // run.progress counts steps, not attempts: s1's completion is progress 1 of 2.
        var progress = events
            .First(e => e.Type == "run.progress").Payload;
        Assert.Equal((1, 2), (progress.GetProperty("completedSteps").GetInt32(), progress.GetProperty("totalSteps").GetInt32()));
    }

    [Fact]
    public async Task StepRunner_FeedsPriorErrorAndOutputIntoRetryInvocation()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(Step("s1", PlanAgent.Retriever, "retrieve", retryPolicy: new RetryPolicy(2, 0)));
        var run = await runs.CreateRunAsync("plan-1");

        var executor = new RetryScriptedExecutor((_, execution, priorFailure) =>
        {
            if (priorFailure is null)
                return Task.FromResult(new StepExecutionResult(false, "partial-out", "boom"));
            return Task.FromResult(new StepExecutionResult(true, "recovered"));
        });

        var executions = await runs.AddExecutionsAsync([Execution(run.Id, "s1")]);
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, (_, _) => Task.CompletedTask);

        var completed = await runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.True(completed);
        Assert.Equal(2, executor.Invocations.Count);
        Assert.Null(executor.Invocations[0].PriorFailure);
        Assert.Equal(new StepFailureContext(Attempt: 1, Error: "boom", Output: "partial-out"),
            executor.Invocations[1].PriorFailure);
    }

    [Fact]
    public async Task StepRunner_ExhaustedRetries_FailsRunWithLastError_PublishesRunFailedOnce_SkipsQueued()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("s1", PlanAgent.Retriever, "retrieve", retryPolicy: new RetryPolicy(2, 0)),
            Step("s2", PlanAgent.Analyzer, "analyze", ["s1"]),
            Step("s3", PlanAgent.Writer, "write", ["s2"]));
        var run = await runs.CreateRunAsync("plan-1");

        var calls = 0;
        var executor = new RetryScriptedExecutor((_, execution, _) => Task.FromResult(
            new StepExecutionResult(false, null, Error: ++calls == 1 ? "first failure" : "second failure")));

        var executions = await runs.AddExecutionsAsync(
            new[] { "s1", "s2", "s3" }.Select(id => Execution(run.Id, id)).ToList());
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, (_, _) => Task.CompletedTask);

        var completed = await runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.False(completed);
        // Only s1 was executed (twice); s2/s3 were never invoked.
        Assert.Equal(["s1", "s1"], executor.Invocations.Select(i => i.StepId).ToArray());

        var failed = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Failed, failed!.Status);
        Assert.Equal("second failure", failed.Error);

        var stored = await runs.GetExecutionsAsync(run.Id);
        var s1 = stored.Single(e => e.StepId == "s1");
        Assert.Equal(ExecutionStatus.Failed, s1.Status);
        Assert.Equal(2, s1.Attempt);
        Assert.Equal("second failure", s1.Output);
        Assert.Equal(ExecutionStatus.Skipped, stored.Single(e => e.StepId == "s2").Status);
        Assert.Equal(ExecutionStatus.Skipped, stored.Single(e => e.StepId == "s3").Status);

        var events = await ReadEventsAsync(hub, run.Id);
        var failedEvents = events.Where(e => e.Type == "run.failed").ToList();
        var failure = Assert.Single(failedEvents);
        Assert.Equal("second failure", failure.Payload.GetProperty("error").GetString());
        Assert.DoesNotContain(events, e => e.Type == "run.completed" || e.Type == "step.output");
        Assert.Equal(["step.started", "step.retrying", "run.failed"], events.Select(e => e.Type).ToArray());
    }

    [Fact]
    public async Task StepRunner_MaxAttemptsOne_DefaultPolicy_BehavesExactlyLikeSequentialRunner()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("s1", PlanAgent.Retriever, "retrieve"),
            Step("s2", PlanAgent.Analyzer, "analyze", ["s1"]));
        var run = await runs.CreateRunAsync("plan-1");

        var executor = new RetryScriptedExecutor((_, execution, _) => Task.FromResult(
            execution.StepId == "s1"
                ? new StepExecutionResult(false, null, "boom")
                : new StepExecutionResult(true, "step output: s2", PromptTokens: 10, CompletionTokens: 5)));

        var executions = await runs.AddExecutionsAsync([Execution(run.Id, "s1"), Execution(run.Id, "s2")]);
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub);

        var completed = await runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.False(completed);
        Assert.Equal(["s1"], executor.Invocations.Select(i => i.StepId).ToArray());

        var failed = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Failed, failed!.Status);
        Assert.Equal("boom", failed.Error);

        var stored = await runs.GetExecutionsAsync(run.Id);
        Assert.Equal(ExecutionStatus.Failed, stored.Single(e => e.StepId == "s1").Status);
        Assert.Equal(1, stored.Single(e => e.StepId == "s1").Attempt);
        Assert.Equal(ExecutionStatus.Skipped, stored.Single(e => e.StepId == "s2").Status);

        var events = await ReadEventsAsync(hub, run.Id);
        Assert.Equal(["step.started", "run.failed"], events.Select(e => e.Type).ToArray());
    }

    [Fact]
    public async Task StepRunner_HonorsBackoffSeconds_BetweenAttempts()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(Step("s1", PlanAgent.Retriever, "retrieve", retryPolicy: new RetryPolicy(2, BackoffSeconds: 2.5)));
        var run = await runs.CreateRunAsync("plan-1");

        var delays = new List<double>();
        var calls = 0;
        var executor = new RetryScriptedExecutor((_, execution, _) =>
            Task.FromResult(++calls == 1
                ? new StepExecutionResult(false, null, "boom")
                : new StepExecutionResult(true, "recovered")));

        var executions = await runs.AddExecutionsAsync([Execution(run.Id, "s1")]);
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub, (seconds, _) =>
        {
            delays.Add(seconds);
            return Task.CompletedTask;
        });

        var completed = await runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.True(completed);
        Assert.Equal([2.5], delays);
    }
}

/// <summary>
/// Scripted executor for the retry tests: records every invocation's step id and the
/// prior failure context the runner fed in, and dispatches to the script callback.
/// </summary>
sealed class RetryScriptedExecutor(
    Func<PlanStep, AgentExecutionRecord, StepFailureContext?, Task<StepExecutionResult>> script) : IStepExecutor
{
    public List<(string StepId, StepFailureContext? PriorFailure)> Invocations { get; } = [];

    public async Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
    {
        Invocations.Add((execution.StepId, priorFailure));
        return await script(step, execution, priorFailure);
    }
}
