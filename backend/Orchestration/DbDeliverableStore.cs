using Microsoft.EntityFrameworkCore;
using DocAI.Data;

namespace DocAI.Orchestration;

/// <summary>
/// Postgres-backed deliverable store. The unique index on run_id makes the
/// "exactly one deliverable per run" invariant hold at the schema level.
/// </summary>
public sealed class DbDeliverableStore(IDbContextFactory<RagDbContext> dbFactory) : IDeliverableStore
{
    public async Task<DeliverableRecord?> GetByRunIdAsync(string runId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Deliverables
            .AsNoTracking()
            .SingleOrDefaultAsync(d => d.RunId == runId, cancellationToken);
        return entity is null ? null : Map(entity);
    }

    public async Task<DeliverableRecord> SaveAsync(DeliverableRecord deliverable, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = new DeliverableEntity
        {
            RunId = deliverable.RunId,
            Title = deliverable.Title,
            Format = deliverable.Format,
            ContentMd = deliverable.ContentMd,
            ReferencesJson = deliverable.ReferencesJson,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Deliverables.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Map(entity);
    }

    static DeliverableRecord Map(DeliverableEntity entity) => new(
        RunId: entity.RunId ?? "",
        Title: entity.Title,
        Format: entity.Format,
        ContentMd: entity.ContentMd,
        ReferencesJson: entity.ReferencesJson,
        CreatedAtUtc: entity.CreatedAt);
}
