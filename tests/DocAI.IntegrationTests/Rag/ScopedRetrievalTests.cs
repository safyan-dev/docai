using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Rag;
using DocAI.Search;

namespace DocAI.IntegrationTests;

/// <summary>
/// T-06: scoped vector retrieval against the shared pgvector app. Fakes the embedding
/// client with deterministic per-document vectors ([1,0,0] for doc A, [0,1,0] for doc B)
/// so cosine similarity ordering is exact.
/// </summary>
[Collection("Integration")]
public sealed class ScopedRetrievalTests(DocAIApp app) : IAsyncLifetime
{
    const string DocA = "a06doc1";
    const string DocB = "b06doc1";
    const string SeedSession = "scoped-retrieval-session";

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        app.Chat.Inner = new FakeChatClient { Reply = "scoped answer " };
        app.FakeEmbeddings.Vectors["find alpha"] = [1f, 0f, 0f];
        app.FakeEmbeddings.Vectors["find beta"] = [0f, 1f, 0f];

        var store = app.Services.GetRequiredService<IVectorStore>();
        store.Add(SeedSession,
        [
            new Chunk(DocA, "alpha.txt", 0, "alpha text one", [1f, 0f, 0f]),
            new Chunk(DocA, "alpha.txt", 1, "alpha text two", [0.9f, 0.1f, 0f]),
        ]);
        store.Add(SeedSession,
        [
            new Chunk(DocB, "beta.md", 0, "beta text one", [0f, 1f, 0f]),
        ]);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public void Search_ScopedToDocA_ReturnsOnlyDocAChunksOrderedBySimilarity()
    {
        var hits = Store().Search([1f, 0f, 0f], documentIds: [DocA]);

        Assert.NotEmpty(hits);
        Assert.All(hits, hit => Assert.Equal(DocA, hit.Chunk.DocId));
        Assert.Equal("alpha text one", hits[0].Chunk.Text);
        Assert.Equal("alpha text two", hits[1].Chunk.Text);
        Assert.Equal(1f, hits[0].Score, 3);
        Assert.True(hits[0].Score > hits[1].Score);
    }

    [Fact]
    public void Search_ScopedToDocB_ReturnsOnlyDocBChunks()
    {
        var hits = Store().Search([1f, 0f, 0f], documentIds: [DocB]);

        Assert.NotEmpty(hits);
        Assert.All(hits, hit => Assert.Equal(DocB, hit.Chunk.DocId));
        Assert.Equal("beta text one", hits[0].Chunk.Text);
    }

    [Fact]
    public void Search_ScopedToUnknownDocumentId_ReturnsEmpty()
    {
        var hits = Store().Search([1f, 0f, 0f], documentIds: ["does-not-exist"]);

        Assert.Empty(hits);
    }

    [Fact]
    public void Search_Unscoped_ReturnsChunksFromBothDocumentsRankedBySimilarity()
    {
        var hits = Store().Search([1f, 0f, 0f]);

        Assert.Equal(
            ["alpha text one", "alpha text two", "beta text one"],
            hits.Select(hit => hit.Chunk.Text).ToList());
        Assert.Equal(1f, hits[0].Score, 3);
        Assert.True(hits[0].Score > hits[1].Score);
        Assert.True(hits[1].Score > hits[2].Score);
    }

    [Fact]
    public async Task DocumentRetriever_WithScope_EmbedsQuestionAndReturnsOnlyScopedContext()
    {
        var retriever = new DocumentRetriever(app.FakeEmbeddings, Store());
        var callsBefore = app.FakeEmbeddings.EmbedCallCount;

        var result = await retriever.RetrieveAsync(SeedSession, "find alpha", documentIds: [DocA]);

        Assert.Contains("alpha text one", result.Context);
        Assert.Contains("alpha text two", result.Context);
        Assert.DoesNotContain("beta text one", result.Context);
        Assert.All(result.Sources, source => Assert.Equal(DocA, source.Chunk.DocId));
        Assert.Equal(callsBefore + 1, app.FakeEmbeddings.EmbedCallCount);
    }

    [Fact]
    public async Task Chat_WithScope_StreamsAnswerAndTraceCitesOnlyScopedDocument()
    {
        var client = app.Client;

        var response = await client.PostAsJsonAsync("/api/chat", new
        {
            sessionId = SeedSession,
            message = "find alpha",
            documentIds = new[] { DocA },
        });
        response.EnsureSuccessStatusCode();

        var events = ParseSseEvents(await response.Content.ReadAsStringAsync());
        var trace = Assert.IsType<TraceEvent>(events[0]);
        Assert.Equal(RagEventDefaults.TraceType, trace.Type);
        Assert.NotEmpty(trace.Sources);
        Assert.All(trace.Sources, source => Assert.Equal("alpha.txt", source.Doc));
        Assert.Contains(trace.Sources, source => source.Text == "alpha text one");
        Assert.DoesNotContain(trace.Sources, source => source.Doc == "beta.md");

        var answer = string.Concat(events.OfType<TokenEvent>().Select(token => token.Text));
        Assert.Equal("scoped answer ", answer);
        Assert.IsType<DoneEvent>(events[^1]);
    }

    [Fact]
    public async Task Chat_Unscoped_StillReturnsBothDocumentsAndDocsEndpointWorks()
    {
        var client = app.Client;

        var chatResponse = await client.PostAsJsonAsync("/api/chat", new
        {
            sessionId = SeedSession,
            message = "find alpha",
        });
        chatResponse.EnsureSuccessStatusCode();

        var events = ParseSseEvents(await chatResponse.Content.ReadAsStringAsync());
        var trace = Assert.IsType<TraceEvent>(events[0]);
        Assert.Contains(trace.Sources, source => source.Doc == "alpha.txt");
        Assert.Contains(trace.Sources, source => source.Doc == "beta.md");

        var docsResponse = await client.GetAsync("/api/docs");
        docsResponse.EnsureSuccessStatusCode();
        var docs = await docsResponse.Content.ReadFromJsonAsync<List<DocumentInfo>>();
        Assert.NotNull(docs);
        Assert.Equal(2, docs.Count);
        Assert.Contains(docs, doc => doc.Name == "alpha.txt");
        Assert.Contains(docs, doc => doc.Name == "beta.md");
    }

    IVectorStore Store() => app.Services.GetRequiredService<IVectorStore>();

    static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web);

    static List<RagEvent> ParseSseEvents(string body)
    {
        var events = new List<RagEvent>();
        foreach (var block in body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!block.StartsWith("data: ", StringComparison.Ordinal)) continue;
            var json = JsonDocument.Parse(block["data: ".Length..]).RootElement;
            events.Add(json.GetProperty("type").GetString() switch
            {
                RagEventDefaults.TraceType => JsonSerializer.Deserialize<TraceEvent>(json.GetRawText(), SseJson)!,
                RagEventDefaults.TokenType => JsonSerializer.Deserialize<TokenEvent>(json.GetRawText(), SseJson)!,
                RagEventDefaults.DoneType => JsonSerializer.Deserialize<DoneEvent>(json.GetRawText(), SseJson)!,
                _ => throw new InvalidOperationException($"Unexpected event type: {json}"),
            });
        }
        return events;
    }
}

/// <summary>Helper constants mirroring RagEvent type discriminators for deserialization.</summary>
file static class RagEventDefaults
{
    public const string TraceType = "trace";
    public const string TokenType = "token";
    public const string DoneType = "done";
}
