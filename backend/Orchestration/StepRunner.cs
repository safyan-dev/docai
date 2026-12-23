using RagLab.Monitoring;

namespace RagLab.Orchestration;

/// <summary>
/// T-16 (sequential loop) extended by T-17 (retry policy). Executes the run's queued
/// executions strictly one at a time in plan step order: starts each execution, publishes
/// step.started, then runs <see cref="IStepExecutor"/> attempts. A failed attempt is
/// persisted on the execution row; while the step's <see cref="RetryPolicy"/> allows more
/// attempts, step.retrying is published ({stepId, attempt, error}), the configured
/// BackoffSeconds elapse (via the injectable <c>backoffDelay</c>, real
/// <see cref="Task.Delay"/> by default), the next attempt begins — incrementing the
/// persisted Attempt — and the executor receives the prior failure through
/// <see cref="StepFailureContext"/> so the agent can correct course.
/// Row shape: ONE execution row per step whose Attempt column holds the FINAL attempt
/// count; intermediate failed attempts are overwritten by the final outcome. step.output
/// is published only for the final attempt; run.progress counts steps, not attempts.
/// Fail-fast semantics: when attempts are exhausted the run fails with the LAST error,
/// run.failed is published once (not per attempt), the T-20 consolidation hook is not
/// invoked, and every still-queued execution is skipped without being executed. When
/// every step has succeeded, the run is completed and run.completed is published last.
/// </summary>
public sealed class StepRunner(
    IRunStore runStore,
    IStepExecutor stepExecutor,
    EventHub eventHub,
    Func<double, CancellationToken, Task>? backoffDelay = null)
{
    /// <summary>Runs the plan's steps to completion. Returns true when the run completed; false when it failed or was cancelled mid-way.</summary>
    public async Task<bool> ExecuteStepsAsync(
        string runId,
        IReadOnlyList<PlanStep> steps,
        IReadOnlyList<AgentExecutionRecord> executions,
        CancellationToken cancellationToken = default)
    {
        var promptTokens = 0;
        var completionTokens = 0;
        for (var index = 0; index < executions.Count; index++)
        {
            var execution = executions[index];
            var current = await runStore.GetRunAsync(runId, cancellationToken);
            if (current is null || current.Status is not RunStatus.Running)
            {
                // Cancelled (or otherwise no longer ours): stop claiming more steps.
                await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                return false;
            }

            var step = steps.Single(s => s.Id == execution.StepId);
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
                        await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                        return false;
                    }

                    // Re-open the failed execution for the next attempt (Attempt += 1).
                    await runStore.BeginExecutionAttemptAsync(execution.Id, attempt, cancellationToken);
                }

                try
                {
                    result = await stepExecutor.ExecuteAsync(step, execution, priorFailure, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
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
                await DelayAsync(retryPolicy.BackoffSeconds, cancellationToken);
                priorFailure = new StepFailureContext(attempt, error, result.Output);
            }

            if (result.Succeeded)
            {
                await runStore.CompleteExecutionAsync(
                    execution.Id, ExecutionStatus.Succeeded, result.Output,
                    result.PromptTokens, result.CompletionTokens, cancellationToken);
                await eventHub.PublishAsync(runId, "step.output",
                    new { stepId = execution.StepId, output = result.Output }, cancellationToken);

                promptTokens += result.PromptTokens;
                completionTokens += result.CompletionTokens;
                await eventHub.PublishAsync(runId, "run.progress",
                    new { completedSteps = index + 1, totalSteps = executions.Count },
                    cancellationToken);
            }
            else
            {
                await runStore.CompleteExecutionAsync(
                    execution.Id, ExecutionStatus.Failed, result.Error, 0, 0, cancellationToken);
                var error = result.Error ?? $"step {execution.StepId} failed";
                await runStore.FailRunAsync(runId, error, cancellationToken);
                await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                await eventHub.PublishAsync(runId, "run.failed", new { error }, cancellationToken);
                return false;
            }
        }

        var finished = await runStore.GetRunAsync(runId, cancellationToken);
        if (finished is { Status: RunStatus.Running })
        {
            await runStore.CompleteRunAsync(runId, promptTokens, completionTokens, cancellationToken);
            await eventHub.PublishAsync(runId, "run.completed",
                new { promptTokens, completionTokens }, cancellationToken);
            return true;
        }

        return false;
    }

    Task DelayAsync(double seconds, CancellationToken cancellationToken) =>
        backoffDelay is null
            ? Task.Delay(TimeSpan.FromSeconds(Math.Max(0, seconds)), cancellationToken)
            : backoffDelay(seconds, cancellationToken);
}
