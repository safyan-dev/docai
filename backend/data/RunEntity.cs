using RagLab.Orchestration;

namespace RagLab.Data;

public sealed class RunEntity
{
    public string Id { get; set; } = "";
    public string PlanId { get; set; } = "";
    public PlanEntity Plan { get; set; } = null!;
    public RunStatus Status { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<AgentExecutionEntity> Executions { get; set; } = [];
}
