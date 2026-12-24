using Microsoft.EntityFrameworkCore;
using DocAI.Data;

namespace DocAI.Orchestration;

public sealed class DbSessionDeliverableStore(IDbContextFactory<RagDbContext> dbFactory) : ISessionDeliverableStore
{
    public async Task<SessionDeliverableRecord> SaveAsync(
        SessionDeliverableRecord deliverable,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = new DeliverableEntity
        {
            ReportId = deliverable.ReportId,
            SessionId = deliverable.SessionId,
            MessageId = deliverable.MessageId,
            Title = deliverable.Title,
            Format = deliverable.Format,
            ContentMd = deliverable.ContentMd,
            ReferencesJson = deliverable.ReferencesJson,
            CreatedAt = deliverable.CreatedAtUtc,
        };
        db.Deliverables.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Map(entity);
    }

    public async Task<SessionDeliverableRecord?> GetByReportIdAsync(
        string reportId,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Deliverables
            .AsNoTracking()
            .SingleOrDefaultAsync(deliverable => deliverable.ReportId == reportId, cancellationToken);
        return entity is null ? null : Map(entity);
    }

    public async Task<SessionDeliverableRecord?> GetLatestAsync(
        string sessionId,
        string? messageId = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.Deliverables
            .AsNoTracking()
            .Where(deliverable => deliverable.SessionId == sessionId);
        if (!string.IsNullOrWhiteSpace(messageId))
            query = query.Where(deliverable => deliverable.MessageId == messageId);

        var entity = await query
            .OrderByDescending(deliverable => deliverable.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        return entity is null ? null : Map(entity);
    }

    static SessionDeliverableRecord Map(DeliverableEntity entity) => new(
        entity.ReportId ?? "",
        entity.SessionId ?? "",
        entity.MessageId,
        entity.Title,
        entity.Format,
        entity.ContentMd,
        entity.ReferencesJson,
        entity.CreatedAt);
}