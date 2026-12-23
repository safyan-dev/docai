using DocAI.Monitoring;

namespace DocAI.Orchestration;

/// <summary>
/// BackgroundService that processes pending runs: claims them via the optimistic CAS in
/// <see cref="IRunStore"/>, creates one queued agent execution per plan step, and hands
/// the loop to <see cref="StepRunner"/> — which executes each step through
/// <see cref="IStepExecutor"/> and publishes lifecycle events through the
/// <see cref="EventHub"/>. Pickup is channel-driven (<see cref="RunQueue"/>); on
/// startup the worker fails orphaned 'running' rows (restart recovery) and enqueues any
/// pending rows left behind, so nothing is stranded by a process restart. A cancelled or
/// failed run stops claiming further steps: remaining queued executions are skipped.
/// T-19: while the worker holds a run it registers the run in the
/// <see cref="RunCancellationRegistry"/> and hands the registry's token to the
/// <see cref="StepRunner"/>, so POST /api/runs/{id}/cancel can abort the in-flight
/// attempt at the step boundary.
/// </summary>
public sealed class RunWorker(
    IRunStore runStore,
    IPlanStore planStore,
    IStepExecutor stepExecutor,
    EventHub eventHub,
    RunQueue runQueue,
    ILogger<RunWorker> logger,
    IConsolidator? consolidator = null,
    RunCancellationRegistry? cancellations = null) : BackgroundService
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

        // T-16: the sequential step loop lives in StepRunner so later cases
        // (T-17 retries, T-18 parallelism, T-19 cancel boundaries) extend it.
        // T-19: register the run's cancellation signal and hand it to the runner, so
        // POST /api/runs/{id}/cancel aborts the in-flight attempt at the boundary.
        var runCancelled = cancellations?.Register(runId) ?? default;
        bool completed;
        try
        {
            var runner = new StepRunner(runStore, stepExecutor, eventHub);
            completed = await runner.ExecuteStepsAsync(runId, steps, executions, cancellationToken, runCancelled);
        }
        finally
        {
            cancellations?.Complete(runId);
        }

        if (completed)
        {
            // T-20: consolidate the completed run's step outputs into its verified deliverable.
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
