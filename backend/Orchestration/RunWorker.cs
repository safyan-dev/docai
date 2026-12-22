using RagLab.Monitoring;

namespace RagLab.Orchestration;

/// <summary>
/// BackgroundService that processes pending runs: claims them via the optimistic CAS in
/// <see cref="IRunStore"/>, creates one queued agent execution per plan step, executes
/// each step through <see cref="IStepExecutor"/>, and publishes lifecycle events through
/// the <see cref="EventHub"/>. Pickup is channel-driven (<see cref="RunQueue"/>); on
/// startup the worker fails orphaned 'running' rows (restart recovery) and enqueues any
/// pending rows left behind, so nothing is stranded by a process restart. A cancelled or
/// failed run stops claiming further steps: remaining queued executions are skipped.
/// </summary>
public sealed class RunWorker(
    IRunStore runStore,
    IPlanStore planStore,
    IStepExecutor stepExecutor,
    EventHub eventHub,
    RunQueue runQueue,
    ILogger<RunWorker> logger,
    IConsolidator? consolidator = null) : BackgroundService
{
    public const string RecoveryError = "recovered after restart";

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Restart recovery: no live worker can be holding these rows.
        var orphaned = await runStore.RecoverOrphanedRunningAsync(RecoveryError, cancellationToken);
        foreach (var runId in orphaned)
            logger.LogWarning("Run {RunId} {Error}", runId, RecoveryError);

        var pending = await runStore.ListRunsAsync(RunStatus.Pending, cancellationToken);
        foreach (var run in pending)
            runQueue.TryEnqueue(run.Id);

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            while (runQueue.TryRead(out var runId))
            {
                try
                {
                    await ProcessRunAsync(runId, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Run {RunId} failed during processing", runId);
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    async Task ProcessRunAsync(string runId, CancellationToken cancellationToken)
    {
        // Single-claim semantics: concurrent workers CAS pending -> running; only one wins.
        if (!await runStore.ClaimRunAsync(runId, cancellationToken)) return;

        var run = await runStore.GetRunAsync(runId, cancellationToken);
        if (run is null) return;

        var planRecord = await planStore.GetAsync(run.PlanId, cancellationToken);
        if (planRecord is null)
        {
            await runStore.FailRunAsync(runId, $"plan {run.PlanId} not found", cancellationToken);
            return;
        }

        await eventHub.PublishAsync(runId, "run.started",
            new { planId = run.PlanId, goal = planRecord.Plan.Goal }, cancellationToken);

        var steps = planRecord.Plan.Steps ?? [];
        var executions = steps.Select(step => new AgentExecutionRecord(
            Id: 0,
            RunId: runId,
            StepId: step.Id,
            Agent: step.Agent,
            Instruction: step.Instruction,
            Status: ExecutionStatus.Queued,
            Attempt: 1,
            Output: null,
            StartedAtUtc: null,
            FinishedAtUtc: null,
            PromptTokens: 0,
            CompletionTokens: 0)).ToList();
        executions = [.. await runStore.AddExecutionsAsync(executions, cancellationToken)];

        var promptTokens = 0;
        var completionTokens = 0;
        foreach (var execution in executions)
        {
            var current = await runStore.GetRunAsync(runId, cancellationToken);
            if (current is null || current.Status is not RunStatus.Running)
            {
                // Cancelled (or otherwise no longer ours): stop claiming more steps.
                await runStore.SkipQueuedExecutionsAsync(runId, cancellationToken);
                return;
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
                    new { completedSteps = executions.IndexOf(execution) + 1, totalSteps = executions.Count },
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
                return;
            }
        }

        var finished = await runStore.GetRunAsync(runId, cancellationToken);
        if (finished is { Status: RunStatus.Running })
        {
            await runStore.CompleteRunAsync(runId, promptTokens, completionTokens, cancellationToken);
            await eventHub.PublishAsync(runId, "run.completed",
                new { promptTokens, completionTokens }, cancellationToken);
            await ConsolidateAsync(runId, cancellationToken);
        }
    }

    // T-20 (additive hook): once every step succeeded and the run completed, consolidate
    // the step outputs into the run's verified deliverable. No-op when no consolidator
    // is bound (unit-test fakes); failures never fail the already-completed run.
    async Task ConsolidateAsync(string runId, CancellationToken cancellationToken)
    {
        if (consolidator is null) return;
        try
        {
            await consolidator.ConsolidateAsync(runId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Run {RunId} deliverable consolidation failed", runId);
        }
    }
}
