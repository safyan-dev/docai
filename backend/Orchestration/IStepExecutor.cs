namespace RagLab.Orchestration;

/// <summary>
/// Seam between the run worker and step execution. T-16 wires the real agent
/// executor (<see cref="RealStepExecutor"/>); the scripted <see cref="NoOpStepExecutor"/>
/// stays available to unit tests.
/// </summary>
public interface IStepExecutor
{
    Task<StepExecutionResult> ExecuteAsync(PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// T-17: context of a step's failed attempt, fed back into the retry invocation so the
/// agent can correct course — the attempt number, the error, and any partial output.
/// </summary>
public sealed record StepFailureContext(int Attempt, string Error, string? Output);

public sealed record StepExecutionResult(
    bool Succeeded,
    string? Output,
    string? Error = null,
    int PromptTokens = 0,
    int CompletionTokens = 0);

/// <summary>Scripted placeholder executor: every step succeeds with canned output and fake usage.</summary>
public sealed class NoOpStepExecutor : IStepExecutor
{
    public Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new StepExecutionResult(
            Succeeded: true,
            Output: $"step output: {execution.StepId}",
            PromptTokens: 10,
            CompletionTokens: 5));
}
