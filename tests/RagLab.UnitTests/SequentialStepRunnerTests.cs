using System.Text.Json;
using RagLab.Contracts;
using RagLab.Documents;
using RagLab.Llm;
using RagLab.Monitoring;
using RagLab.Orchestration;
using RagLab.Search;
using RagLab.Tools;

namespace RagLab.UnitTests;

/// <summary>
/// T-16: sequential step runner. Drives the extracted StepRunner with a scripted
/// IStepExecutor fake (invocation order, controllable outcomes, per-step snapshots of
/// the store) and the RealStepExecutor with a fake chat client (context chaining,
/// input-scope documents, tool declaration and allowlisted tool calls). Retries
/// (T-17), parallelism (T-18) and cancel-at-boundary (T-19) are later cases.
/// </summary>
public sealed class SequentialStepRunnerTests
{
    static readonly string[] StepIds = ["s1", "s2", "s3"];

    static PlanStep Step(
        string id,
        PlanAgent agent,
        string instruction,
        IReadOnlyList<string>? dependsOn = null,
        IReadOnlyList<string>? tools = null,
        PlanInputScope? inputScope = null) =>
        new(Id: id, Agent: agent, Title: id, Instruction: instruction,
            DependsOn: dependsOn ?? [], InputScope: inputScope, Tools: tools ?? []);

    static PlanDocument Plan(params PlanStep[] steps) =>
        new(Goal: "test goal", Steps: [.. steps]);

    static AgentExecutionRecord Execution(
        string runId,
        string stepId,
        PlanAgent agent,
        string instruction,
        ExecutionStatus status = ExecutionStatus.Queued,
        string? output = null) =>
        new(0, runId, stepId, agent, instruction, status, 1, output, null, null, 0, 0);

    static async Task<List<string>> ReadEventTypesAsync(EventHub hub, string runId)
    {
        var types = new List<string>();
        await foreach (var envelope in hub.SubscribeAsync(runId))
        {
            if (envelope.Type == EventHub.SnapshotComplete) break;
            types.Add(envelope.Type);
        }
        return types;
    }

    static RealStepExecutor RealExecutor(
        IRunStore runs,
        IChatClient chat,
        IToolRegistry? registry = null,
        IVectorSearch? search = null) =>
        new(chat, runs, registry ?? new ToolRegistry(), new StubEmbeddings(), search ?? new StubVectorSearch([]));

    [Fact]
    public async Task StepRunner_ExecutesSteps_StrictlyInPlanOrder_EvenWhenExecutorDelays()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("s1", PlanAgent.Retriever, "retrieve"),
            Step("s2", PlanAgent.Analyzer, "analyze", ["s1"]),
            Step("s3", PlanAgent.Writer, "write", ["s2"]));
        var run = await runs.CreateRunAsync("plan-1");

        // Deterministically mirror: later steps delay longer, and each invocation
        // snapshots the store so the test can prove the previous step was already
        // completed (output persisted) before this one started.
        var invocationSnapshots = new Dictionary<string, List<(string StepId, ExecutionStatus Status)>>();
        var executor = new ScriptedStepExecutor(async (_, execution) =>
        {
            invocationSnapshots[execution.StepId] = [.. (await runs.GetExecutionsAsync(run.Id))
                .Where(e => e.StepId != execution.StepId)
                .Select(e => (e.StepId, e.Status))];
            await Task.Delay(execution.StepId switch { "s1" => 0, "s2" => 40, "s3" => 90, _ => 0 });
            return new StepExecutionResult(
                Succeeded: true, Output: $"step output: {execution.StepId}",
                PromptTokens: 10, CompletionTokens: 5);
        });

        var executions = await runs.AddExecutionsAsync(
            StepIds.Select(id => Execution(run.Id, id, PlanAgent.Retriever, id)).ToList());
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub);

        var completed = await runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.True(completed);
        Assert.Equal(StepIds, executor.ExecutedSteps);

        var stored = await runs.GetExecutionsAsync(run.Id);
        Assert.Equal(StepIds, stored.Select(e => e.StepId).ToArray());
        Assert.All(stored, e => Assert.Equal(ExecutionStatus.Succeeded, e.Status));
        Assert.All(stored, e => Assert.Equal(1, e.Attempt));
        Assert.Equal(
            ["step output: s1", "step output: s2", "step output: s3"],
            stored.Select(e => e.Output).ToArray());

        Assert.Equal(["s1"], invocationSnapshots["s2"].Where(s => s.Status is ExecutionStatus.Succeeded).Select(s => s.StepId));
        Assert.Equal(StepIds[..2], invocationSnapshots["s3"].Where(s => s.Status is ExecutionStatus.Succeeded).Select(s => s.StepId));

        var finished = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Completed, finished!.Status);

        var types = await ReadEventTypesAsync(hub, run.Id);
        Assert.Equal(
        [
            "step.started", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "step.started", "step.output", "run.progress",
            "run.completed",
        ], types);
    }

    [Fact]
    public async Task StepRunner_FailingStep_FailsRun_SkipsRemaining_AndPublishesNoRunCompleted()
    {
        var runs = new FakeRunStore();
        var hub = new EventHub();
        var plan = Plan(
            Step("s1", PlanAgent.Retriever, "retrieve"),
            Step("s2", PlanAgent.Analyzer, "analyze", ["s1"]),
            Step("s3", PlanAgent.Writer, "write", ["s2"]));
        var run = await runs.CreateRunAsync("plan-1");

        var executor = new ScriptedStepExecutor((_, execution) => Task.FromResult(
            execution.StepId == "s2"
                ? new StepExecutionResult(Succeeded: false, Output: null, Error: "boom")
                : new StepExecutionResult(
                    Succeeded: true, Output: $"step output: {execution.StepId}",
                    PromptTokens: 10, CompletionTokens: 5)));

        var executions = await runs.AddExecutionsAsync(
            StepIds.Select(id => Execution(run.Id, id, PlanAgent.Retriever, id)).ToList());
        Assert.True(await runs.ClaimRunAsync(run.Id));
        var runner = new StepRunner(runs, executor, hub);

        var completed = await runner.ExecuteStepsAsync(run.Id, plan.Steps!, executions);

        Assert.False(completed);
        Assert.Equal(["s1", "s2"], executor.ExecutedSteps);

        var failed = await runs.GetRunAsync(run.Id);
        Assert.Equal(RunStatus.Failed, failed!.Status);
        Assert.Equal("boom", failed.Error);

        var stored = await runs.GetExecutionsAsync(run.Id);
        Assert.Equal(ExecutionStatus.Succeeded, stored.Single(e => e.StepId == "s1").Status);
        Assert.Equal("step output: s1", stored.Single(e => e.StepId == "s1").Output);
        Assert.Equal(ExecutionStatus.Failed, stored.Single(e => e.StepId == "s2").Status);
        Assert.Equal(ExecutionStatus.Skipped, stored.Single(e => e.StepId == "s3").Status);

        var types = await ReadEventTypesAsync(hub, run.Id);
        Assert.Equal(
        [
            "step.started", "step.output", "run.progress",
            "step.started",
            "run.failed",
        ], types);
    }

    [Fact]
    public async Task RealStepExecutor_ChainsPriorStepOutput_IntoNextStepPrompt()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");
        var executions = await runs.AddExecutionsAsync([
            Execution(run.Id, "s1", PlanAgent.Retriever, "retrieve context",
                status: ExecutionStatus.Succeeded, output: "OUTPUT-FROM-S1"),
            Execution(run.Id, "s2", PlanAgent.Writer, "write the summary",
                status: ExecutionStatus.Running),
        ]);

        var chat = new FakeChatClient { Reply = "s2 final output" };
        var executor = RealExecutor(runs, chat);

        var result = await executor.ExecuteAsync(
            Step("s2", PlanAgent.Writer, "write the summary", ["s1"]), executions[1]);

        Assert.True(result.Succeeded);
        Assert.Equal("s2 final output", result.Output);

        var user = Assert.Single(chat.LastStreamRequest, m => m.Role == "user");
        Assert.Contains("write the summary", user.Content);
        Assert.Contains("OUTPUT-FROM-S1", user.Content);
    }

    [Fact]
    public async Task RealStepExecutor_IncludesInstruction_AndInputScopeDocumentChunks()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");
        var executions = await runs.AddExecutionsAsync([
            Execution(run.Id, "s1", PlanAgent.Retriever, "collect the context", status: ExecutionStatus.Running),
        ]);

        var chat = new FakeChatClient { Reply = "done" };
        var search = new StubVectorSearch([
            new RetrievedChunk(new Chunk("doc1", "notes.txt", 0, "SCOPED-CHUNK-TEXT", []), 0.9f),
        ]);
        var executor = RealExecutor(runs, chat, search: search);

        var result = await executor.ExecuteAsync(
            Step("s1", PlanAgent.Retriever, "collect the context",
                inputScope: new PlanInputScope(DocumentIds: ["doc1"])),
            executions[0]);

        Assert.True(result.Succeeded);
        var user = Assert.Single(chat.LastStreamRequest, m => m.Role == "user");
        Assert.Contains("collect the context", user.Content);
        Assert.Contains("SCOPED-CHUNK-TEXT", user.Content);
    }

    [Fact]
    public async Task RealStepExecutor_DeclaresStepTools_ToChatClient()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");
        var executions = await runs.AddExecutionsAsync([
            Execution(run.Id, "s1", PlanAgent.Retriever, "retrieve", status: ExecutionStatus.Running),
        ]);

        var registry = new ToolRegistry([new StubTool("search_docs")]);
        var chat = new FakeChatClient { Reply = "done" };
        var executor = RealExecutor(runs, chat, registry);

        var result = await executor.ExecuteAsync(
            Step("s1", PlanAgent.Retriever, "retrieve", tools: ["search_docs"]), executions[0]);

        Assert.True(result.Succeeded);
        Assert.NotNull(chat.LastTools);
        var declared = Assert.Single(chat.LastTools!);
        Assert.Equal("search_docs", declared.Function!.Name);
    }

    [Fact]
    public async Task RealStepExecutor_ExecutesModelToolCalls_ThroughRegistryAllowlist()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");
        var executions = await runs.AddExecutionsAsync([
            Execution(run.Id, "s1", PlanAgent.Retriever, "retrieve", status: ExecutionStatus.Running),
        ]);

        var registry = new ToolRegistry([new StubTool("search_docs")]);
        var chat = new FakeChatClient
        {
            Reply = "final answer",
            CompleteToolCalls = [
                new ChatToolCall("call-1", Function: new ChatFunctionCall("search_docs", """{"query":"plans"}""")),
            ],
        };
        var executor = RealExecutor(runs, chat, registry);

        var result = await executor.ExecuteAsync(
            Step("s1", PlanAgent.Retriever, "retrieve", tools: ["search_docs"]), executions[0]);

        Assert.True(result.Succeeded);
        Assert.Equal("final answer", result.Output);
        Assert.Contains(registry.Log, entry => entry.ToolName == "search_docs" && entry.InvokedBy == "s1");

        var toolMessage = Assert.Single(chat.LastStreamRequest, m => m.Role == "tool");
        Assert.Equal("stub result", toolMessage.Content);
        Assert.Equal("call-1", toolMessage.ToolCallId);
    }

    [Fact]
    public async Task RealStepExecutor_PromptContainsPriorStepOutputs_ForEachLaterStep()
    {
        var runs = new FakeRunStore();
        var run = await runs.CreateRunAsync("plan-1");
        var executions = await runs.AddExecutionsAsync([
            Execution(run.Id, "s1", PlanAgent.Retriever, "retrieve", status: ExecutionStatus.Succeeded, output: "OUT-1"),
            Execution(run.Id, "s2", PlanAgent.Analyzer, "analyze", status: ExecutionStatus.Succeeded, output: "OUT-2"),
            Execution(run.Id, "s3", PlanAgent.Writer, "write", status: ExecutionStatus.Running),
        ]);

        var chat = new FakeChatClient { Reply = "done" };
        var executor = RealExecutor(runs, chat);

        await executor.ExecuteAsync(Step("s3", PlanAgent.Writer, "write", ["s1", "s2"]), executions[2]);

        var user = Assert.Single(chat.LastStreamRequest, m => m.Role == "user");
        Assert.Contains("OUT-1", user.Content);
        Assert.Contains("OUT-2", user.Content);
    }
}

/// <summary>Deterministic embedding stub: always returns the unit vector.</summary>
sealed class StubEmbeddings : IEmbeddingClient
{
    public Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
        Task.FromResult<float[][]>([[1f, 0f, 0f]]);
}

/// <summary>Deterministic search stub: returns the scripted chunks for every query.</summary>
sealed class StubVectorSearch(IReadOnlyList<RetrievedChunk> results) : IVectorSearch
{
    public IReadOnlyList<RetrievedChunk> Search(float[] query, int k = 4, IReadOnlyCollection<string>? documentIds = null) =>
        results;
}

/// <summary>Minimal scripted tool for registry wiring tests.</summary>
sealed class StubTool(string name) : ITool
{
    public string Name => name;
    public string Description => $"stub {name}";
    public JsonElement Parameters => JsonSerializer.SerializeToElement(new { type = "object", properties = new { } });

    public Task<ToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken = default) =>
        Task.FromResult(ToolResult.Ok("stub result"));
}
