namespace RagLab.Orchestration;

/// <summary>
/// Seam between the run worker and step execution. T-13 ships a scripted no-op
/// implementation; the real agent executor arrives with T-16.
/// </summary>
public interface IStepExecutor
{
    Task<StepExecutionResult> ExecuteAsync(PlanStep step, AgentExecutionRecord execution, CancellationToken cancellationToken = default);
}

public sealed record StepExecutionResult(
    bool Succeeded,
    string? Output,
    string? Error = null,
    int PromptTokens = 0,
    int CompletionTokens = 0);

/// <summary>Scripted placeholder executor: every step succeeds with canned output and fake usage.</summary>
public sealed class NoOpStepExecutor : IStepExecutor
{
    public Task<StepExecutionResult> ExecuteAsync(PlanStep step, AgentExecutionRecord execution, CancellationToken cancellationToken = default) =>
        Task.FromResult(new StepExecutionResult(
            Succeeded: true,
            Output: $"step output: {execution.StepId}",
            PromptTokens: 10,
            CompletionTokens: 5));
}
