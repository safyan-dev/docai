using RagLab.Contracts;
using RagLab.Llm;
using RagLab.Orchestration;
using Xunit;

namespace RagLab.UnitTests;

public class PlannerTests
{
    const string ValidPlanJson = """
        {
          "goal": "summarize the selected document",
          "steps": [
            { "id": "s1", "agent": "retriever", "title": "collect context", "instruction": "retrieve relevant chunks",
              "tools": ["search_docs"] },
            { "id": "s2", "agent": "writer", "title": "write summary", "instruction": "summarize the retrieved context",
              "dependsOn": ["s1"], "tools": ["summarize"] }
          ],
          "deliverable": { "title": "summary report", "format": "report" }
        }
        """;

    [Fact]
    public async Task ValidLlmJson_ReturnsPlanWithZeroIssues_AndRequestsJsonMode()
    {
        var fake = new FakeChatClient { Reply = ValidPlanJson };
        var counting = new PlannerRecordingChatClient(fake);
        var planner = new Planner(counting);

        var plan = await planner.CreatePlanAsync("summarize doc d1", ["d1"]);

        Assert.NotNull(plan);
        Assert.Empty(PlanValidator.Validate(plan));
        Assert.Equal(1, counting.CompleteCalls);
        Assert.True(fake.LastJsonMode);
        var request = fake.LastStreamRequest;
        Assert.Equal(2, request.Count);
        Assert.Equal("system", request[0].Role);
        Assert.Equal("user", request[1].Role);
        Assert.Contains("summarize doc d1", request[1].Content);
        Assert.Contains("d1", request[1].Content);
        Assert.Contains("search_docs", request[0].Content);
        Assert.Contains("retriever", request[0].Content);
    }

    [Fact]
    public async Task ValidLlmJson_StepToolsAndAgents_AreFromCatalog()
    {
        var planner = new Planner(new FakeChatClient { Reply = ValidPlanJson });

        var plan = await planner.CreatePlanAsync("summarize doc d1", ["d1"]);

        Assert.All(plan.Steps ?? [], step =>
        {
            Assert.NotEqual(PlanAgent.Unknown, step.Agent);
            Assert.All(step.Tools ?? [], tool => Assert.Contains(tool, PlanToolCatalog.ToolNames));
        });
    }

    [Fact]
    public async Task MalformedLlmJson_TypedFailureWithParseMessage()
    {
        var planner = new Planner(new FakeChatClient { Reply = "this is not json" });

        var ex = await Assert.ThrowsAsync<PlannerException>(() =>
            planner.CreatePlanAsync("summarize doc d1", ["d1"]));

        Assert.Equal(PlannerFailureKind.Parse, ex.Kind);
        Assert.NotEmpty(ex.Message);
    }

    [Fact]
    public async Task LlmJsonFailingValidator_TypedValidationFailureWithIssueDetails()
    {
        const string badToolJson = """
            {
              "goal": "summarize",
              "steps": [
                { "id": "s1", "agent": "writer", "title": "work", "instruction": "do work",
                  "tools": ["web_browse"] }
              ]
            }
            """;
        var planner = new Planner(new FakeChatClient { Reply = badToolJson });

        var ex = await Assert.ThrowsAsync<PlannerException>(() =>
            planner.CreatePlanAsync("summarize doc d1", ["d1"]));

        Assert.Equal(PlannerFailureKind.Validation, ex.Kind);
        Assert.Contains(PlanIssueCode.UnknownTool.ToString(), ex.Message);
        Assert.Contains("web_browse", ex.Message);
    }

    [Fact]
    public async Task LlmJsonWithDanglingDependency_TypedValidationFailure()
    {
        const string danglingJson = """
            {
              "goal": "summarize",
              "steps": [
                { "id": "s1", "agent": "writer", "title": "work", "instruction": "do work",
                  "dependsOn": ["ghost"] }
              ]
            }
            """;
        var planner = new Planner(new FakeChatClient { Reply = danglingJson });

        var ex = await Assert.ThrowsAsync<PlannerException>(() =>
            planner.CreatePlanAsync("summarize doc d1", ["d1"]));

        Assert.Equal(PlannerFailureKind.Validation, ex.Kind);
        Assert.Contains("ghost", ex.Message);
    }

    // Documented behavior choice: an empty or null document set means no applicable
    // documents for the task, so the planner fails with a typed NoApplicableDocuments
    // exception BEFORE any LLM call. Zero-step plans never reach storage (PlanValidator
    // rejects them as NoSteps), so failing early is the only consistent outcome.
    [Fact]
    public async Task EmptyDocumentSet_TypedNoApplicableDocumentsFailure_NoLlmCall()
    {
        var counting = new PlannerRecordingChatClient(new FakeChatClient { Reply = ValidPlanJson });
        var planner = new Planner(counting);

        var ex = await Assert.ThrowsAsync<PlannerException>(() =>
            planner.CreatePlanAsync("summarize doc d1", []));

        Assert.Equal(PlannerFailureKind.NoApplicableDocuments, ex.Kind);
        Assert.Contains("document", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, counting.CompleteCalls);
    }

    [Fact]
    public async Task NullDocumentSet_TypedNoApplicableDocumentsFailure()
    {
        var counting = new PlannerRecordingChatClient(new FakeChatClient { Reply = ValidPlanJson });
        var planner = new Planner(counting);

        var ex = await Assert.ThrowsAsync<PlannerException>(() =>
            planner.CreatePlanAsync("summarize doc d1", null));

        Assert.Equal(PlannerFailureKind.NoApplicableDocuments, ex.Kind);
        Assert.Equal(0, counting.CompleteCalls);
    }
}

public class InMemoryPlanStoreTests
{
    static PlanDocument SamplePlan() => new(
        Goal: "summarize",
        Steps: [new PlanStep("s1", PlanAgent.Writer, "t", "do work", [], null, ["summarize"])]);

    [Fact]
    public async Task Save_ReturnsDraftRecordWithIdAndTimestamp()
    {
        var store = new InMemoryPlanStore();

        var record = await store.SaveAsync(SamplePlan());

        Assert.False(string.IsNullOrWhiteSpace(record.Id));
        Assert.Equal(PlanStatus.Draft, record.Status);
        Assert.True(record.CreatedAt <= DateTimeOffset.UtcNow);
        Assert.Equal("summarize", record.Plan.Goal);
    }

    [Fact]
    public async Task Get_SavedPlan_RoundTrips()
    {
        var store = new InMemoryPlanStore();
        var saved = await store.SaveAsync(SamplePlan());

        var loaded = await store.GetAsync(saved.Id);

        Assert.NotNull(loaded);
        Assert.Equal(saved.Id, loaded.Id);
        Assert.Equal(PlanStatus.Draft, loaded.Status);
        Assert.Equal("summarize", loaded.Plan.Goal);
    }

    [Fact]
    public async Task Get_UnknownId_ReturnsNull()
    {
        var store = new InMemoryPlanStore();

        Assert.Null(await store.GetAsync("nope"));
    }

    [Fact]
    public async Task List_ReturnsAllSavedPlans()
    {
        var store = new InMemoryPlanStore();
        await store.SaveAsync(SamplePlan());
        await store.SaveAsync(SamplePlan());

        var all = await store.ListAsync();

        Assert.Equal(2, all.Count);
        Assert.All(all, record => Assert.Equal(PlanStatus.Draft, record.Status));
    }
}

/// <summary>Wraps a chat client to count non-streaming completions (planner calls).</summary>
sealed class PlannerRecordingChatClient(IChatClient inner) : IChatClient
{
    public int CompleteCalls { get; private set; }

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
    {
        CompleteCalls++;
        return inner.CompleteAsync(messages, cancellationToken);
    }

    public Task<ChatCompletion> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        bool jsonMode,
        CancellationToken cancellationToken = default)
    {
        CompleteCalls++;
        return inner.CompleteAsync(messages, tools, jsonMode, cancellationToken);
    }

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        => inner.StreamAsync(messages, cancellationToken);

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        CancellationToken cancellationToken = default)
        => inner.StreamAsync(messages, tools, cancellationToken);
}
