using RagLab.Orchestration;

namespace RagLab.Data;

public sealed class PlanEntity
{
    public string Id { get; set; } = "";
    public string PlanJson { get; set; } = "";
    public PlanStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public List<RunEntity> Runs { get; set; } = [];
}
