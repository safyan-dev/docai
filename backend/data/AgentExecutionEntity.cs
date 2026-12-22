using RagLab.Orchestration;

namespace RagLab.Data;

public sealed class AgentExecutionEntity
{
    public long Id { get; set; }
    public string RunId { get; set; } = "";
    public RunEntity Run { get; set; } = null!;
    public string StepId { get; set; } = "";
    public PlanAgent Agent { get; set; }
    public string Instruction { get; set; } = "";
    public ExecutionStatus Status { get; set; }
    public int Attempt { get; set; }
    public string? Output { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
}
