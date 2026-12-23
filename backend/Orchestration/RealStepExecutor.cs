using System.Text;
using System.Text.Json;
using RagLab.Llm;
using RagLab.Search;
using RagLab.Tools;

namespace RagLab.Orchestration;

/// <summary>
/// T-16: the real step executor, replacing the T-13 scripted no-op. Builds the agent
/// prompt from the step instruction, the step's input-scope documents (direct
/// <see cref="IVectorSearch"/> over the declared document ids) and the outputs of the
/// step's already-succeeded predecessors (context chaining), declares the step's
/// allowed tools via <see cref="IToolRegistry"/>, and calls the agent LLM through
/// <see cref="IChatClient"/>. Model tool calls are executed through the registry with
/// the step's tool list as the allowlist, followed by one final completion. Output and
/// status come back to the worker via <see cref="StepExecutionResult"/>; any exception
/// propagates so the run fails fast.
/// </summary>
public sealed class RealStepExecutor(
    IChatClient chat,
    IRunStore runStore,
    IToolRegistry toolRegistry,
    IEmbeddingClient embeddings,
    IVectorSearch search) : IStepExecutor
{
    public async Task<StepExecutionResult> ExecuteAsync(
        PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
    {
        var priorOutputs = (await runStore.GetExecutionsAsync(execution.RunId, cancellationToken))
            .Where(e => e.StepId != execution.StepId &&
                        e.Status is ExecutionStatus.Succeeded &&
                        e.Output is not null)
            .Select(e => (e.StepId, Output: e.Output!))
            .ToList();

        var messages = new List<ChatMessage>
        {
            new("system",
                $"You are the {step.Agent} agent executing step '{step.Id}' ({step.Title}). " +
                "Follow the step instruction exactly and produce the step output."),
            new("user", await BuildUserPromptAsync(step, priorOutputs, priorFailure, cancellationToken)),
        };

        var tools = DeclareTools(step);
        var completion = await chat.CompleteAsync(messages, tools, jsonMode: false, cancellationToken);

        if (completion.ToolCalls is { Count: > 0 })
        {
            var followUp = new List<ChatMessage>(messages)
            {
                new("assistant", completion.Content, completion.ToolCalls),
            };
            foreach (var call in completion.ToolCalls)
            {
                var invocation = new ToolInvocation(
                    ParseArguments(call.Function?.Arguments),
                    InvokedBy: execution.StepId,
                    DocumentScope: step.InputScope?.DocumentIds);
                var result = await toolRegistry.ExecuteAsync(
                    call.Function?.Name ?? string.Empty,
                    invocation,
                    allowedTools: step.Tools,
                    cancellationToken);
                followUp.Add(new ChatMessage("tool", result.Content, ToolCallId: call.Id));
            }

            completion = await chat.CompleteAsync(followUp, null, jsonMode: false, cancellationToken);
        }

        return new StepExecutionResult(Succeeded: true, Output: completion.Content);
    }

    async Task<string> BuildUserPromptAsync(
        PlanStep step,
        IReadOnlyList<(string StepId, string Output)> priorOutputs,
        StepFailureContext? priorFailure,
        CancellationToken cancellationToken)
    {
        var prompt = new StringBuilder()
            .AppendLine($"Step instruction: {step.Instruction}")
            .AppendLine();

        if (priorFailure is not null)
        {
            // T-17: feed the failed attempt back so the agent can correct course.
            prompt.AppendLine($"Previous attempt {priorFailure.Attempt} failed with error: {priorFailure.Error}");
            if (priorFailure.Output is not null)
                prompt.AppendLine($"Previous attempt output (correct it rather than repeat it): {priorFailure.Output}");
            prompt.AppendLine();
        }

        var documentIds = step.InputScope?.DocumentIds;
        if (documentIds is { Count: > 0 })
        {
            var queryVector = (await embeddings.EmbedAsync([step.Instruction], cancellationToken))[0];
            var hits = search.Search(queryVector, k: 4, documentIds);
            if (hits.Count > 0)
            {
                prompt.AppendLine("Input documents:");
                for (var i = 0; i < hits.Count; i++)
                    prompt.AppendLine($"[{i + 1}] ({hits[i].Chunk.DocName}) {hits[i].Chunk.Text}");
                prompt.AppendLine();
            }
        }

        if (priorOutputs.Count > 0)
        {
            prompt.AppendLine("Prior step outputs:");
            foreach (var (stepId, output) in priorOutputs)
                prompt.AppendLine($"[{stepId}] {output}");
        }

        return prompt.ToString().TrimEnd();
    }

    IReadOnlyList<ChatTool>? DeclareTools(PlanStep step)
    {
        var tools = (step.Tools ?? [])
            .Select(name => toolRegistry.Get(name))
            .OfType<ITool>()
            .Select(tool => new ChatTool(Function: new ChatToolDefinition(tool.Name, tool.Description, tool.Parameters)))
            .ToList();
        return tools.Count > 0 ? tools : null;
    }

    static JsonElement ParseArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return ToolInvocation.EmptyArguments;
        try
        {
            return JsonDocument.Parse(arguments).RootElement.Clone();
        }
        catch (JsonException)
        {
            return ToolInvocation.EmptyArguments;
        }
    }
}
