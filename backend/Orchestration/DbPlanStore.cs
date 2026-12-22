using Microsoft.EntityFrameworkCore;
using RagLab.Data;

namespace RagLab.Orchestration;

/// <summary>Postgres-backed plan persistence: the plan document is stored as JSONB.</summary>
public sealed class DbPlanStore(IDbContextFactory<RagDbContext> dbFactory) : IPlanStore
{
    public async Task<PlanRecord> SaveAsync(PlanDocument plan, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = new PlanEntity
        {
            Id = Guid.NewGuid().ToString("N"),
            PlanJson = PlanParser.Serialize(plan),
            Status = PlanStatus.Draft,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Plans.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return Map(entity);
    }

    public async Task<PlanRecord?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Plans.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        return entity is null ? null : Map(entity);
    }

    public async Task<IReadOnlyList<PlanRecord>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entities = await db.Plans.OrderBy(p => p.CreatedAt).ToListAsync(cancellationToken);
        return [.. entities.Select(Map)];
    }

    public async Task<PlanRecord?> UpdateStatusAsync(
        string id,
        PlanStatus status,
        string? approvedBy = null,
        DateTimeOffset? approvedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.Plans.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (entity is null) return null;

        entity.Status = status;
        entity.ApprovedBy = approvedBy;
        entity.ApprovedAt = approvedAtUtc;
        await db.SaveChangesAsync(cancellationToken);
        return Map(entity);
    }

    static PlanRecord Map(PlanEntity entity) => new(
        Id: entity.Id,
        Plan: PlanParser.Parse(entity.PlanJson).Document ?? new PlanDocument(),
        Status: entity.Status,
        CreatedAt: entity.CreatedAt,
        ApprovedBy: entity.ApprovedBy,
        ApprovedAtUtc: entity.ApprovedAt);
}
