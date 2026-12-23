namespace RagLab.Orchestration;

/// <summary>The consolidated deliverable of a completed run (T-20).</summary>
public sealed record DeliverableRecord(
    string RunId,
    string Title,
    string Format,
    string ContentMd,
    string ReferencesJson,
    DateTimeOffset CreatedAtUtc);

/// <summary>Persistence for run deliverables: exactly one per run.</summary>
public interface IDeliverableStore
{
    Task<DeliverableRecord?> GetByRunIdAsync(string runId, CancellationToken cancellationToken = default);

    Task<DeliverableRecord> SaveAsync(DeliverableRecord deliverable, CancellationToken cancellationToken = default);
}
