namespace RagLab.Orchestration;

/// <summary>Lifecycle states of a run (FR: run persistence, T-13).</summary>
public enum RunStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>Lifecycle states of a single agent step execution within a run.</summary>
public enum ExecutionStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Skipped,
}

public sealed record RunRecord(
    string Id,
    string PlanId,
    RunStatus Status,
    string? Error,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    int PromptTokens,
    int CompletionTokens,
    DateTimeOffset CreatedAtUtc);

public sealed record AgentExecutionRecord(
    long Id,
    string RunId,
    string StepId,
    PlanAgent Agent,
    string Instruction,
    ExecutionStatus Status,
    int Attempt,
    string? Output,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    int PromptTokens,
    int CompletionTokens);

/// <summary>
/// CRUD and status transitions for runs and their agent executions. Status changes are
/// optimistic compare-and-set updates (UPDATE ... WHERE id = @id AND status = @expected)
/// so that concurrent workers can never both claim the same pending run — chosen over
/// SELECT ... FOR UPDATE SKIP LOCKED because claims are single-row, no-transaction CAS.
/// </summary>
public interface IRunStore
{
    Task<RunRecord> CreateRunAsync(string planId, CancellationToken cancellationToken = default);

    Task<RunRecord?> GetRunAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RunRecord>> ListRunsAsync(RunStatus? status = null, CancellationToken cancellationToken = default);

    /// <summary>CAS pending -> running (sets started_at). False when the run is not pending.</summary>
    Task<bool> ClaimRunAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>CAS pending|running -> cancelled (sets finished_at). False for terminal runs.</summary>
    Task<bool> CancelRunAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>CAS pending|running -> failed with the given error. False for terminal runs.</summary>
    Task<bool> FailRunAsync(string id, string error, CancellationToken cancellationToken = default);

    /// <summary>CAS running -> completed with accumulated token usage.</summary>
    Task<bool> CompleteRunAsync(string id, int promptTokens, int completionTokens, CancellationToken cancellationToken = default);

    /// <summary>Persists queued executions and returns them with their assigned ids.</summary>
    Task<IReadOnlyList<AgentExecutionRecord>> AddExecutionsAsync(IReadOnlyList<AgentExecutionRecord> executions, CancellationToken cancellationToken = default);

    /// <summary>CAS queued -> running (sets started_at).</summary>
    Task<bool> StartExecutionAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T-17: re-opens a failed execution for a retry attempt — CAS queued|failed -> running,
    /// sets the Attempt counter and resets started_at. False when the execution is not re-openable.
    /// </summary>
    Task<bool> BeginExecutionAttemptAsync(long id, int attempt, CancellationToken cancellationToken = default);

    Task<bool> CompleteExecutionAsync(
        long id,
        ExecutionStatus status,
        string? output,
        int promptTokens,
        int completionTokens,
        CancellationToken cancellationToken = default);

    /// <summary>Marks every still-queued execution of a run skipped — used when a run stops claiming steps (cancel/failure).</summary>
    Task SkipQueuedExecutionsAsync(string runId, CancellationToken cancellationToken = default);

    /// <summary>Executions of a run in creation (plan step) order.</summary>
    Task<IReadOnlyList<AgentExecutionRecord>> GetExecutionsAsync(string runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restart recovery: every run still marked running (no live worker can be holding it)
    /// is failed with the given error. Returns the recovered run ids.
    /// </summary>
    Task<IReadOnlyList<string>> RecoverOrphanedRunningAsync(string error, CancellationToken cancellationToken = default);
}
