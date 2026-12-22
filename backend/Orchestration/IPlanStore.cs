namespace RagLab.Orchestration;

/// <summary>
/// Lifecycle states of a persisted plan, mirroring <see cref="PlanApprovalState"/> one to one.
/// </summary>
public enum PlanStatus
{
    Draft,
    AwaitingApproval,
    Approved,
    Discarded,
}

public sealed record PlanRecord(
    string Id,
    PlanDocument Plan,
    PlanStatus Status,
    DateTimeOffset CreatedAt,
    string? ApprovedBy = null,
    DateTimeOffset? ApprovedAtUtc = null);

/// <summary>
/// Persistence for planner output. The in-memory implementation ships with T-11 and stays
/// available to unit tests; T-13 adds a DB-backed store and registers that in DI.
/// </summary>
public interface IPlanStore
{
    Task<PlanRecord> SaveAsync(PlanDocument plan, CancellationToken cancellationToken = default);

    Task<PlanRecord?> GetAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlanRecord>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists an approval-gate transition decided by <see cref="PlanStateMachine"/>.
    /// Returns the updated record, or null when the plan id is unknown.
    /// </summary>
    Task<PlanRecord?> UpdateStatusAsync(
        string id,
        PlanStatus status,
        string? approvedBy = null,
        DateTimeOffset? approvedAtUtc = null,
        CancellationToken cancellationToken = default);
}

public sealed class InMemoryPlanStore : IPlanStore
{
    readonly object gate = new();
    readonly List<PlanRecord> records = [];

    public Task<PlanRecord> SaveAsync(PlanDocument plan, CancellationToken cancellationToken = default)
    {
        var record = new PlanRecord(
            Id: Guid.NewGuid().ToString("N"),
            Plan: plan,
            Status: PlanStatus.Draft,
            CreatedAt: DateTimeOffset.UtcNow);
        lock (gate) records.Add(record);
        return Task.FromResult(record);
    }

    public Task<PlanRecord?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            var record = records.FirstOrDefault(r => r.Id == id);
            return Task.FromResult(record);
        }
    }

    public Task<IReadOnlyList<PlanRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            IReadOnlyList<PlanRecord> snapshot = [.. records];
            return Task.FromResult(snapshot);
        }
    }

    public Task<PlanRecord?> UpdateStatusAsync(
        string id,
        PlanStatus status,
        string? approvedBy = null,
        DateTimeOffset? approvedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            var index = records.FindIndex(r => r.Id == id);
            if (index < 0) return Task.FromResult<PlanRecord?>(null);

            var updated = records[index] with
            {
                Status = status,
                ApprovedBy = approvedBy,
                ApprovedAtUtc = approvedAtUtc,
            };
            records[index] = updated;
            return Task.FromResult<PlanRecord?>(updated);
        }
    }
}
