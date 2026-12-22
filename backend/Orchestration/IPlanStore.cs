namespace RagLab.Orchestration;

public enum PlanStatus
{
    Draft,
}

public sealed record PlanRecord(string Id, PlanDocument Plan, PlanStatus Status, DateTimeOffset CreatedAt);

/// <summary>
/// Persistence for planner output. The in-memory implementation ships with T-11;
/// T-13 swaps in a DB-backed store without changing call sites.
/// </summary>
public interface IPlanStore
{
    Task<PlanRecord> SaveAsync(PlanDocument plan, CancellationToken cancellationToken = default);

    Task<PlanRecord?> GetAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlanRecord>> ListAsync(CancellationToken cancellationToken = default);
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
}
