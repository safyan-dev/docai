using RagLab.Monitoring;

namespace RagLab.Orchestration;

/// <summary>
/// T-16: the sequential step loop, extracted from <see cref="RunWorker"/> so later cases
/// (T-17 retries, T-18 parallelism, T-19 cancel boundaries) can extend it. Executes the
/// run's queued executions strictly one at a time in plan step order: starts each
/// execution, publishes step.started, runs <see cref="IStepExecutor"/>, persists the
/// outcome, then publishes step.output and run.progress(n/total). Fail-fast semantics:
/// the first failing step fails the run and every still-queued execution is skipped
/// without being executed — no retries, no parallel steps. When every step has
/// succeeded, the run is completed and run.completed is published last.
/// </summary>
public sealed class StepRunner(
    IRunStore runStore,
    IStepExecutor stepExecutor,
    EventHub eventHub)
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

            await runStore.StartExecutionAsync(execution.Id, cancellationToken);
            await eventHub.PublishAsync(runId, "step.started",
                new { stepId = execution.StepId, agent = execution.Agent.ToString() }, cancellationToken);

            var step = steps.Single(s => s.Id == execution.StepId);
            StepExecutionResult result;
            try
            {
                result = await stepExecutor.ExecuteAsync(step, execution, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = new StepExecutionResult(false, null, ex.Message);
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
}
