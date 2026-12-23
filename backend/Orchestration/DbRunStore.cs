using Microsoft.EntityFrameworkCore;
using RagLab.Data;

namespace RagLab.Orchestration;

/// <summary>
/// Postgres-backed run/executions store. All status transitions are optimistic CAS
/// updates (single UPDATE with a status predicate); see <see cref="IRunStore"/>.
/// </summary>
public sealed class DbRunStore(IDbContextFactory<RagDbContext> dbFactory) : IRunStore
{
    public async Task<RunRecord> CreateRunAsync(string planId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = new RunEntity
        {
            Id = Guid.NewGuid().ToString("N"),
            PlanId = planId,
            Status = RunStatus.Pending,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Runs.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Map(entity);
    }

    public async Task<RunRecord?> GetRunAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Runs.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        return entity is null ? null : Map(entity);
    }

    public async Task<IReadOnlyList<RunRecord>> ListRunsAsync(RunStatus? status = null, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        IQueryable<RunEntity> query = db.Runs;
        if (status is not null) query = query.Where(r => r.Status == status);

        var entities = await query.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(cancellationToken);
        return [.. entities.Select(Map)];
    }

    public async Task<bool> ClaimRunAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var claimed = await db.Runs
            .Where(r => r.Id == id && r.Status == RunStatus.Pending)
            .ExecuteUpdateAsync(update => update
                .SetProperty(r => r.Status, RunStatus.Running)
                .SetProperty(r => r.StartedAt, now), cancellationToken);
        return claimed == 1;
    }

    public async Task<bool> CancelRunAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var cancelled = await db.Runs
            .Where(r => r.Id == id && (r.Status == RunStatus.Pending || r.Status == RunStatus.Running))
            .ExecuteUpdateAsync(update => update
                .SetProperty(r => r.Status, RunStatus.Cancelled)
                .SetProperty(r => r.FinishedAt, now), cancellationToken);
        return cancelled == 1;
    }

    public async Task<bool> FailRunAsync(string id, string error, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var failed = await db.Runs
            .Where(r => r.Id == id && (r.Status == RunStatus.Pending || r.Status == RunStatus.Running))
            .ExecuteUpdateAsync(update => update
                .SetProperty(r => r.Status, RunStatus.Failed)
                .SetProperty(r => r.Error, error)
                .SetProperty(r => r.FinishedAt, now), cancellationToken);
        return failed == 1;
    }

    public async Task<bool> CompleteRunAsync(string id, int promptTokens, int completionTokens, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var completed = await db.Runs
            .Where(r => r.Id == id && r.Status == RunStatus.Running)
            .ExecuteUpdateAsync(update => update
                .SetProperty(r => r.Status, RunStatus.Completed)
                .SetProperty(r => r.PromptTokens, promptTokens)
                .SetProperty(r => r.CompletionTokens, completionTokens)
                .SetProperty(r => r.FinishedAt, now), cancellationToken);
        return completed == 1;
    }

    public async Task<IReadOnlyList<AgentExecutionRecord>> AddExecutionsAsync(IReadOnlyList<AgentExecutionRecord> executions, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        foreach (var record in executions)
        {
            db.AgentExecutions.Add(new AgentExecutionEntity
            {
                RunId = record.RunId,
                StepId = record.StepId,
                Agent = record.Agent,
                Instruction = record.Instruction,
                Status = record.Status,
                Attempt = record.Attempt,
            });
        }
        await db.SaveChangesAsync(cancellationToken);
        return [.. db.AgentExecutions.Local.OrderBy(e => e.Id).Select(Map)];
    }

    public async Task<bool> StartExecutionAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var started = await db.AgentExecutions
            .Where(e => e.Id == id && e.Status == ExecutionStatus.Queued)
            .ExecuteUpdateAsync(update => update
                .SetProperty(e => e.Status, ExecutionStatus.Running)
                .SetProperty(e => e.StartedAt, now), cancellationToken);
        return started == 1;
    }

    public async Task<bool> BeginExecutionAttemptAsync(long id, int attempt, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var reOpened = await db.AgentExecutions
            .Where(e => e.Id == id &&
                        (e.Status == ExecutionStatus.Queued || e.Status == ExecutionStatus.Failed))
            .ExecuteUpdateAsync(update => update
                .SetProperty(e => e.Status, ExecutionStatus.Running)
                .SetProperty(e => e.Attempt, attempt)
                .SetProperty(e => e.StartedAt, now), cancellationToken);
        return reOpened == 1;
    }

    public async Task<bool> CompleteExecutionAsync(
        long id,
        ExecutionStatus status,
        string? output,
        int promptTokens,
        int completionTokens,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var completed = await db.AgentExecutions
            .Where(e => e.Id == id)
            .ExecuteUpdateAsync(update => update
                .SetProperty(e => e.Status, status)
                .SetProperty(e => e.Output, output)
                .SetProperty(e => e.PromptTokens, promptTokens)
                .SetProperty(e => e.CompletionTokens, completionTokens)
                .SetProperty(e => e.FinishedAt, now), cancellationToken);
        return completed == 1;
    }

    public async Task SkipQueuedExecutionsAsync(string runId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        await db.AgentExecutions
            .Where(e => e.RunId == runId && e.Status == ExecutionStatus.Queued)
            .ExecuteUpdateAsync(update => update
                .SetProperty(e => e.Status, ExecutionStatus.Skipped)
                .SetProperty(e => e.FinishedAt, now), cancellationToken);
    }

    public async Task<IReadOnlyList<AgentExecutionRecord>> GetExecutionsAsync(string runId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entities = await db.AgentExecutions
            .Where(e => e.RunId == runId)
            .OrderBy(e => e.Id)
            .ToListAsync(cancellationToken);
        return [.. entities.Select(Map)];
    }

    public async Task<IReadOnlyList<string>> RecoverOrphanedRunningAsync(string error, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var ids = await db.Runs
            .Where(r => r.Status == RunStatus.Running)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
        if (ids.Count == 0) return [];

        var now = DateTimeOffset.UtcNow;
        await db.Runs
            .Where(r => ids.Contains(r.Id) && r.Status == RunStatus.Running)
            .ExecuteUpdateAsync(update => update
                .SetProperty(r => r.Status, RunStatus.Failed)
                .SetProperty(r => r.Error, error)
                .SetProperty(r => r.FinishedAt, now), cancellationToken);
        return ids;
    }

    static RunRecord Map(RunEntity entity) => new(
        Id: entity.Id,
        PlanId: entity.PlanId,
        Status: entity.Status,
        Error: entity.Error,
        StartedAtUtc: entity.StartedAt,
        FinishedAtUtc: entity.FinishedAt,
        PromptTokens: entity.PromptTokens,
        CompletionTokens: entity.CompletionTokens,
        CreatedAtUtc: entity.CreatedAt);

    static AgentExecutionRecord Map(AgentExecutionEntity entity) => new(
        Id: entity.Id,
        RunId: entity.RunId,
        StepId: entity.StepId,
        Agent: entity.Agent,
        Instruction: entity.Instruction,
        Status: entity.Status,
        Attempt: entity.Attempt,
        Output: entity.Output,
        StartedAtUtc: entity.StartedAt,
        FinishedAtUtc: entity.FinishedAt,
        PromptTokens: entity.PromptTokens,
        CompletionTokens: entity.CompletionTokens);
}
