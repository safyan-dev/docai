using DocAI.Monitoring;

namespace DocAI.Orchestration;

/// <summary>
/// T-16 (sequential loop) extended by T-17 (retry policy), T-18 (bounded parallel
/// ready-set execution) and T-19 (cancel at the step boundary). Schedules executions in
/// ready-set waves: repeatedly selects every queued execution whose DependsOn steps have
/// all succeeded (the ready set, in plan order) and runs it concurrently with the others,
/// bounded by <paramref name="maxParallelism"/> concurrent step executions (default 3,
/// per D-03's cap 2–3; injectable so tests can pin it). Each ready step still runs the
/// full per-step lifecycle: starts the execution row, publishes step.started, then runs
/// <see cref="IStepExecutor"/> attempts. A failed attempt is persisted on the execution
/// row; while the step's <see cref="RetryPolicy"/> allows more attempts, step.retrying
/// is published ({stepId, attempt, error}), the configured BackoffSeconds elapse (via
/// the injectable <c>backoffDelay</c>, real <see cref="Task.Delay"/> by default), the
/// next attempt begins — incrementing the persisted Attempt — and the executor receives
/// the prior failure through <see cref="StepFailureContext"/> so the agent can correct
/// course. Row shape: ONE execution row per step whose Attempt column holds the FINAL
/// attempt count; step.output is published only for the final attempt; run.progress
/// counts steps, not attempts (completedSteps rises monotonically 1..N).
/// Dependents never start before all their dependencies succeeded: a step joins only
/// the wave after the wave in which its last dependency succeeded.
/// Fail-fast semantics: when a wave settles and any step exhausted its attempts, the
/// run fails (with the first failing step's error in plan order), run.failed is
/// published once (not per attempt or per step), the T-20 consolidation hook is not
/// invoked, and every still-queued execution is skipped. When every step has
/// succeeded, the run is completed and run.completed is published last.
/// T-19 cancel semantics (chosen: ABORT the in-flight attempt — see decision log D-19):
/// each attempt runs on a token linked to the worker's stop token and the run's
/// cancellation signal (<paramref name="runCancelledToken"/>, fed from
/// <see cref="RunCancellationRegistry"/>). When the run is cancelled, the in-flight
/// attempt is aborted at once; its partial result is discarded and its execution row is
/// marked Skipped (matching T-13's terminal set — there is no separate Cancelled
/// execution status). An attempt that completes cleanly before the abort reaches it
/// commits its result (cooperative abort). No new wave, step or retry attempt starts
/// after cancel, the run's completed-run token totals are not written, run.failed is
/// never published for a cancelled run, and the T-20 consolidation hook is not invoked.
/// </summary>
public sealed class StepRunner(
    IRunStore runStore,
    IStepExecutor stepExecutor,
    EventHub eventHub,
    Func<double, CancellationToken, Task>? backoffDelay = null,
    int maxParallelism = 3)
{
    /// <summary>Runs the plan's steps to completion. Returns true when the run completed; false when it failed or was cancelled mid-way.</summary>
    public async Task<bool> ExecuteStepsAsync(
        string runId,
        IReadOnlyList<PlanStep> steps,
        IReadOnlyList<AgentExecutionRecord> executions,
        CancellationToken cancellationToken = default,
        CancellationToken runCancelledToken = default)
    {
        var stepById = steps.ToDictionary(step => step.Id);
        var queue = new Queue<AgentExecutionRecord>(executions);
        var succeeded = new HashSet<string>();
        var semaphore = new SemaphoreSlim(Math.Max(1, maxParallelism));
        var progress = new WaveProgress(eventHub, runId, executions.Count);
        var promptTokens = 0;
        var completionTokens = 0;

        while (queue.Count > 0)
        {
            var current = await runStore.GetRunAsync(runId, cancellationToken);
            if (current is null || current.Status is not RunStatus.Running)
            {
                // Cancelled (or otherwise no longer ours): stop claiming more steps.
                await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                return false;
            }

            var ready = new List<AgentExecutionRecord>();
            var blocked = new Queue<AgentExecutionRecord>();
            while (queue.Count > 0)
            {
                var execution = queue.Dequeue();
                var dependencies = stepById[execution.StepId].DependsOn ?? [];
                if (dependencies.All(succeeded.Contains)) ready.Add(execution);
                else blocked.Enqueue(execution);
            }

            if (ready.Count == 0)
            {
                // Unvalidated plan with unresolvable dependencies: fail deterministically.
                var error = $"plan has unresolvable dependencies for step '{blocked.Peek().StepId}'";
                await runStore.FailRunAsync(runId, error, cancellationToken);
                await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                await eventHub.PublishAsync(runId, "run.failed", new { error }, cancellationToken);
                return false;
            }

            foreach (var execution in blocked) queue.Enqueue(execution);

            // T-18: the ready set runs concurrently, bounded by the semaphore. Each
            // member keeps the full per-step lifecycle (start → retry loop → persist →
            // events) from T-16/T-17.
            var outcomes = await Task.WhenAll(
                ready.Select(execution => ExecuteStepAsync(
                    runId, stepById[execution.StepId], execution,
                    semaphore, progress, cancellationToken, runCancelledToken)));

            if (outcomes.Any(o => o.Status is StepWaveStatus.RunNotRunning))
            {
                await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                return false;
            }

            var failure = Array.Find(outcomes, o => o.Status is StepWaveStatus.Failed);
            if (failure.StepId is not null)
            {
                // T-19: the run may have been cancelled while the wave ran (an attempt
                // that completed despite the abort can still report failure); cancel wins
                // over fail — no run.failed event for an already-cancelled run.
                var midWave = await runStore.GetRunAsync(runId, cancellationToken);
                if (midWave is null || midWave.Status is not RunStatus.Running)
                {
                    await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                    return false;
                }

                var error = failure.Error ?? $"step {failure.StepId} failed";
                await runStore.FailRunAsync(runId, error, cancellationToken);
                await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                await eventHub.PublishAsync(runId, "run.failed", new { error }, cancellationToken);
                return false;
            }

            foreach (var outcome in outcomes)
            {
                succeeded.Add(outcome.StepId);
                promptTokens += outcome.PromptTokens;
                completionTokens += outcome.CompletionTokens;
            }
        }

        var finished = await runStore.GetRunAsync(runId, cancellationToken);
        if (finished is { Status: RunStatus.Running })
        {
            // T-19: only publish run.completed when the completion CAS actually won —
            // a cancel racing the final check must not produce a completed event.
            if (await runStore.CompleteRunAsync(runId, promptTokens, completionTokens, cancellationToken))
            {
                await eventHub.PublishAsync(runId, "run.completed",
                    new { promptTokens, completionTokens }, cancellationToken);
                return true;
            }
        }

        return false;
    }

    async Task<StepOutcome> ExecuteStepAsync(
        string runId,
        PlanStep step,
        AgentExecutionRecord execution,
        SemaphoreSlim semaphore,
        WaveProgress progress,
        CancellationToken cancellationToken,
        CancellationToken runCancelledToken)
    {
        await semaphore.WaitAsync(cancellationToken);
        try
        {
            var current = await runStore.GetRunAsync(runId, cancellationToken);
            if (current is null || current.Status is not RunStatus.Running)
                return new(execution.StepId, StepWaveStatus.RunNotRunning, null, 0, 0);

            var retryPolicy = step.RetryPolicy ?? new RetryPolicy();
            var maxAttempts = Math.Max(1, retryPolicy.MaxAttempts);

            await runStore.StartExecutionAsync(execution.Id, cancellationToken);
            await eventHub.PublishAsync(runId, "step.started",
                new { stepId = execution.StepId, agent = execution.Agent.ToString() }, cancellationToken);

            StepFailureContext? priorFailure = null;
            StepExecutionResult result;
            for (var attempt = 1; ; attempt++)
            {
                if (attempt > 1)
                {
                    // Cancel mid-retry: stop without failing the (already terminal) run.
                    current = await runStore.GetRunAsync(runId, cancellationToken);
                    if (current is null || current.Status is not RunStatus.Running)
                    {
                        await AbandonExecutionAsync(execution.Id, cancellationToken);
                        return new(execution.StepId, StepWaveStatus.RunNotRunning, null, 0, 0);
                    }

                    // Re-open the failed execution for the next attempt (Attempt += 1).
                    await runStore.BeginExecutionAttemptAsync(execution.Id, attempt, cancellationToken);
                }

                // T-19: each attempt runs on a token linked to the worker's stop token
                // and the run's cancellation signal, so cancelling the run aborts the
                // in-flight attempt at once.
                using var attemptToken = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, runCancelledToken);
                try
                {
                    result = await stepExecutor.ExecuteAsync(step, execution, priorFailure, attemptToken.Token);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (runCancelledToken.IsCancellationRequested)
                {
                    // T-19 cancel-at-boundary (abort): discard the partial result, mark
                    // the execution row skipped, emit no step.output, start no retry.
                    await AbandonExecutionAsync(execution.Id, cancellationToken);
                    return new(execution.StepId, StepWaveStatus.RunNotRunning, null, 0, 0);
                }
                catch (Exception ex)
                {
                    result = new StepExecutionResult(false, null, ex.Message);
                }

                if (result.Succeeded || attempt >= maxAttempts) break;

                // Persist the failed attempt, announce the retry, honor the backoff.
                await runStore.CompleteExecutionAsync(
                    execution.Id, ExecutionStatus.Failed, result.Error, 0, 0, cancellationToken);
                var error = result.Error ?? $"step {execution.StepId} failed";
                await eventHub.PublishAsync(runId, "step.retrying",
                    new { stepId = execution.StepId, attempt = attempt + 1, error }, cancellationToken);
                try
                {
                    // The backoff also listens to the abort signal: a cancel during
                    // backoff stops the step immediately (no further attempt starts).
                    await DelayAsync(retryPolicy.BackoffSeconds, attemptToken.Token);
                }
                catch (OperationCanceledException) when (runCancelledToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    await AbandonExecutionAsync(execution.Id, cancellationToken);
                    return new(execution.StepId, StepWaveStatus.RunNotRunning, null, 0, 0);
                }
                priorFailure = new StepFailureContext(attempt, error, result.Output);
            }

            if (result.Succeeded)
            {
                await runStore.CompleteExecutionAsync(
                    execution.Id, ExecutionStatus.Succeeded, result.Output,
                    result.PromptTokens, result.CompletionTokens, cancellationToken);
                await eventHub.PublishAsync(runId, "step.output",
                    new { stepId = execution.StepId, output = result.Output }, cancellationToken);

                var completed = progress.RecordSucceeded(cancellationToken);
                return new(execution.StepId, StepWaveStatus.Succeeded, null,
                    result.PromptTokens, result.CompletionTokens);
            }

            await runStore.CompleteExecutionAsync(
                execution.Id, ExecutionStatus.Failed, result.Error, 0, 0, cancellationToken);
            return new(execution.StepId, StepWaveStatus.Failed, result.Error, 0, 0);
        }
        finally
        {
            semaphore.Release();
        }

        // T-19: the cancelled attempt's row becomes Skipped (terminal, partial output
        // discarded) so the execution set settles without a completed-looking step.
        async Task AbandonExecutionAsync(long id, CancellationToken ct) =>
            await runStore.CompleteExecutionAsync(id, ExecutionStatus.Skipped, null, 0, 0, ct);
    }

    Task DelayAsync(double seconds, CancellationToken cancellationToken) =>
        backoffDelay is null
            ? Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds)), cancellationToken)
            : backoffDelay(seconds, cancellationToken);
}

enum StepWaveStatus
{
    Succeeded,
    Failed,
    RunNotRunning,
}

readonly record struct StepOutcome(string StepId, StepWaveStatus Status, string? Error, int PromptTokens, int CompletionTokens);

/// <summary>
/// Per-run progress counter for a single ExecuteStepsAsync invocation: assigns each
/// success its ordinal and publishes run.progress under the lock, so completedSteps
/// rises monotonically in event order even when wave members finish concurrently.
/// </summary>
sealed class WaveProgress(EventHub eventHub, string runId, int totalSteps)
{
    readonly object gate = new();
    int completed;

    public int RecordSucceeded(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            completed++;
            eventHub.PublishAsync(runId, "run.progress",
                new { completedSteps = completed, totalSteps }, cancellationToken);
            return completed;
        }
    }
}
