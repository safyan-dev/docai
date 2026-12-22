using System.Text.Json;
using RagLab.Contracts;
using RagLab.Documents;
using RagLab.Llm;
using RagLab.Search;
using RagLab.Tools;
using Xunit;

namespace RagLab.UnitTests;

/// <summary>
/// T-15: read-only tool catalog (search_docs, read_doc_chunk, summarize) behind a
/// registry that enforces allowlists, logs every call, and never throws raw
/// exceptions — failures surface as structured ToolResult errors.
/// </summary>
public sealed class ToolRegistryTests
{
    const string Caller = "test-agent";

    static ToolRegistry CreateRegistry(
        SearchMemoryVectorStore? store = null,
        FakeEmbeddingClient? embeddings = null,
        FakeChatClient? chat = null,
        ITool? extra = null)
    {
        store ??= CreateStore();
        embeddings ??= new FakeEmbeddingClient { DefaultVector = [1f, 0f] };
        chat ??= new FakeChatClient();
        var tools = new List<ITool>
        {
            new SearchDocsTool(embeddings, store),
            new ReadDocChunkTool(store),
            new SummarizeTool(chat, store),
        };
        if (extra is not null) tools.Add(extra);
        return new ToolRegistry(tools);
    }

    static SearchMemoryVectorStore CreateStore()
    {
        var store = new SearchMemoryVectorStore();
        store.Add(
        [
            new Chunk("doc1", "Doc One", 0, "alpha chunk", [1f, 0f]),
            new Chunk("doc1", "Doc One", 1, "alpha beta chunk", [0.9f, 0.1f]),
        ]);
        store.Add(
        [
            new Chunk("doc2", "Doc Two", 0, "unrelated chunk", [0f, 1f]),
        ]);
        return store;
    }

    static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();

    static ToolInvocation Invoke(string json, string invokedBy = Caller) =>
        new(Args(json), invokedBy);

    // ---- registry resolution ----

    [Fact]
    public void Registry_ResolvesEachOfTheThreeFixedToolsByName()
    {
        var registry = CreateRegistry();

        Assert.Equal("search_docs", registry.Get("search_docs")!.Name);
        Assert.Equal("read_doc_chunk", registry.Get("read_doc_chunk")!.Name);
        Assert.Equal("summarize", registry.Get("summarize")!.Name);
        Assert.Null(registry.Get("nonexistent"));
    }

    [Fact]
    public async Task Registry_UnknownTool_ReturnsStructuredErrorIncludingRequestedName()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync("nope", Invoke("{}"));

        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.UnknownTool, result.Error!.Code);
        Assert.Contains("nope", result.Error.Message);
    }

    // ---- allowlist enforcement ----

    sealed class CountingTool : ITool
    {
        public int CallCount;

        public string Name => "counting";
        public string Description => "counting wrapper tool";
        public JsonElement Parameters => JsonSerializer.SerializeToElement(new { type = "object" });

        public Task<ToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref CallCount);
            return Task.FromResult(ToolResult.Ok("counted"));
        }
    }

    [Fact]
    public async Task Registry_ToolNotInAllowedSet_IsDeniedAndNeverExecutes()
    {
        var counting = new CountingTool();
        var registry = CreateRegistry(extra: counting);

        var result = await registry.ExecuteAsync("counting", Invoke("{}"), allowedTools: ["search_docs"]);

        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.PermissionDenied, result.Error!.Code);
        Assert.Equal(0, counting.CallCount);
    }

    [Fact]
    public async Task Registry_ToolInAllowedSet_Executes()
    {
        var counting = new CountingTool();
        var registry = CreateRegistry(extra: counting);

        var result = await registry.ExecuteAsync("counting", Invoke("{}"), allowedTools: ["counting"]);

        Assert.True(result.Success);
        Assert.Equal("counted", result.Content);
        Assert.Equal(1, counting.CallCount);
    }

    // ---- logging ----

    [Fact]
    public async Task Registry_LogsOneRecordPerExecutedCall_WithCallerDurationAndResultSize()
    {
        var registry = CreateRegistry();

        await registry.ExecuteAsync("search_docs", Invoke("""{ "query": "alpha" }"""));

        var entry = Assert.Single(registry.Log);
        Assert.Equal("search_docs", entry.ToolName);
        Assert.Equal(Caller, entry.InvokedBy);
        Assert.True(entry.DurationMs >= 0);
        Assert.True(entry.Success);
        Assert.True(entry.ResultSize > 0);
        Assert.Null(entry.ErrorCode);
    }

    [Fact]
    public async Task Registry_LogsFailedCallsWithError()
    {
        var registry = CreateRegistry();

        await registry.ExecuteAsync("nope", Invoke("{}"));

        var entry = Assert.Single(registry.Log); // failed lookup still logs one call record
        Assert.Equal("nope", entry.ToolName);
        Assert.False(entry.Success);
        Assert.Equal(ToolErrorCodes.UnknownTool, entry.ErrorCode);
        Assert.Equal(0, entry.ResultSize);
    }

    // ---- search_docs ----

    [Fact]
    public async Task SearchDocs_ReturnsMatchingChunks()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync("search_docs", Invoke("""{ "query": "alpha" }"""));

        Assert.True(result.Success);
        Assert.Contains("alpha chunk", result.Content);
        Assert.Contains("alpha beta chunk", result.Content);
    }

    [Fact]
    public async Task SearchDocs_RespectsK()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync("search_docs", Invoke("""{ "query": "alpha", "k": 1 }"""));

        Assert.True(result.Success);
        Assert.Contains("alpha chunk", result.Content);
        Assert.DoesNotContain("unrelated chunk", result.Content);
    }

    [Fact]
    public async Task SearchDocs_RespectsDocumentIdsScope()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync(
            "search_docs", Invoke("""{ "query": "alpha", "documentIds": ["doc2"] }"""));

        Assert.True(result.Success);
        Assert.Contains("unrelated chunk", result.Content);
        Assert.DoesNotContain("alpha chunk", result.Content);
    }

    // ---- read_doc_chunk ----

    [Fact]
    public async Task ReadDocChunk_ReturnsRequestedChunkText()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync(
            "read_doc_chunk", Invoke("""{ "documentId": "doc1", "chunkIndex": 1 }"""));

        Assert.True(result.Success);
        Assert.Equal("alpha beta chunk", result.Content);
    }

    [Fact]
    public async Task ReadDocChunk_UnknownDocument_ReturnsStructuredNotFoundError()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync(
            "read_doc_chunk", Invoke("""{ "documentId": "missing", "chunkIndex": 0 }"""));

        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.NotFound, result.Error!.Code);
        Assert.Contains("missing", result.Error.Message);
    }

    [Fact]
    public async Task ReadDocChunk_OutOfRangeChunkIndex_ReturnsStructuredNotFoundError()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync(
            "read_doc_chunk", Invoke("""{ "documentId": "doc1", "chunkIndex": 7 }"""));

        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.NotFound, result.Error!.Code);
    }

    // ---- summarize ----

    [Fact]
    public async Task Summarize_ReturnsChatCompletion_AndSendsSummarizationInstructionWithInput()
    {
        var chat = new FakeChatClient { Reply = "summary text" };
        var registry = CreateRegistry(chat: chat);

        var result = await registry.ExecuteAsync("summarize", Invoke("""{ "text": "long input text" }"""));

        Assert.True(result.Success);
        Assert.Equal("summary text", result.Content);

        var message = Assert.Single(chat.LastStreamRequest).Content;
        Assert.Contains("long input text", message);
        Assert.Contains("summar", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Summarize_ByDocumentIdAndChunkRange_SendsSelectedChunkText()
    {
        var chat = new FakeChatClient { Reply = "summary text" };
        var registry = CreateRegistry(chat: chat);

        var result = await registry.ExecuteAsync(
            "summarize", Invoke("""{ "documentId": "doc1", "fromChunk": 1, "toChunk": 1 }"""));

        Assert.True(result.Success);
        Assert.Equal("summary text", result.Content);

        var message = Assert.Single(chat.LastStreamRequest).Content;
        Assert.Contains("alpha beta chunk", message);
        Assert.DoesNotContain("alpha chunk\n", message);
    }

    [Fact]
    public async Task Summarize_UnknownDocument_ReturnsStructuredNotFoundError()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync("summarize", Invoke("""{ "documentId": "missing" }"""));

        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.NotFound, result.Error!.Code);
    }

    // ---- argument validation ----

    [Fact]
    public async Task SearchDocs_MissingRequiredQuery_ReturnsInvalidArguments_AndToolNotExecuted()
    {
        var embeddings = new FakeEmbeddingClient();
        var registry = CreateRegistry(embeddings: embeddings);

        var result = await registry.ExecuteAsync("search_docs", Invoke("{}"));

        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.InvalidArguments, result.Error!.Code);
        Assert.Equal(0, embeddings.EmbedCallCount);
    }

    [Fact]
    public async Task SearchDocs_WrongTypeArgument_ReturnsInvalidArguments()
    {
        var embeddings = new FakeEmbeddingClient();
        var registry = CreateRegistry(embeddings: embeddings);

        var result = await registry.ExecuteAsync(
            "search_docs", Invoke("""{ "query": "alpha", "k": "five" }"""));

        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.InvalidArguments, result.Error!.Code);
        Assert.Equal(0, embeddings.EmbedCallCount);
    }

    [Fact]
    public async Task ReadDocChunk_MissingRequiredArguments_ReturnsInvalidArguments()
    {
        var registry = CreateRegistry();

        var result = await registry.ExecuteAsync("read_doc_chunk", Invoke("{}"));

        Assert.False(result.Success);
        Assert.Equal(ToolErrorCodes.InvalidArguments, result.Error!.Code);
    }

    // ---- read-only contract ----

    [Fact]
    public async Task Tools_ReadOnly_NeitherToolMutatesTheStore()
    {
        var store = CreateStore();
        var registry = CreateRegistry(store: store);

        await registry.ExecuteAsync("search_docs", Invoke("""{ "query": "alpha" }"""));
        await registry.ExecuteAsync("read_doc_chunk", Invoke("""{ "documentId": "doc1", "chunkIndex": 0 }"""));
        await registry.ExecuteAsync("summarize", Invoke("""{ "documentId": "doc1" }"""));

        var documents = store.GetDocuments();
        Assert.Equal(2, documents.Count);
        Assert.Equal(2, store.GetChunks("doc1")!.TotalChunks);
        Assert.Equal(1, store.GetChunks("doc2")!.TotalChunks);
    }
}
