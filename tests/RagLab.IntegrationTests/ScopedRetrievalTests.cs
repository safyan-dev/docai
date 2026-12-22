using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RagLab.Llm;
using RagLab.Contracts;
using RagLab.Documents;
using RagLab.Rag;
using RagLab.Search;
using Testcontainers.PostgreSql;
using Xunit;

namespace RagLab.IntegrationTests;

/// <summary>
/// T-06: scoped vector retrieval against a real pgvector container. Fakes the LLM and
/// embedding clients with deterministic per-document vectors ([1,0,0] for doc A,
/// [0,1,0] for doc B) so cosine similarity ordering is exact.
/// </summary>
public sealed class ScopedRetrievalTests : IClassFixture<ScopedRetrievalFixture>
{
    readonly ScopedRetrievalFixture fixture;

    public ScopedRetrievalTests(ScopedRetrievalFixture fixture) => this.fixture = fixture;

    [Fact]
    public void Search_ScopedToDocA_ReturnsOnlyDocAChunksOrderedBySimilarity()
    {
        var hits = fixture.Store.Search([1f, 0f, 0f], documentIds: [ScopedRetrievalFixture.DocA]);

        Assert.NotEmpty(hits);
        Assert.All(hits, hit => Assert.Equal(ScopedRetrievalFixture.DocA, hit.Chunk.DocId));
        Assert.Equal("alpha text one", hits[0].Chunk.Text);
        Assert.Equal("alpha text two", hits[1].Chunk.Text);
        Assert.Equal(1f, hits[0].Score, 3);
        Assert.True(hits[0].Score > hits[1].Score);
    }

    [Fact]
    public void Search_ScopedToDocB_ReturnsOnlyDocBChunks()
    {
        var hits = fixture.Store.Search([1f, 0f, 0f], documentIds: [ScopedRetrievalFixture.DocB]);

        Assert.NotEmpty(hits);
        Assert.All(hits, hit => Assert.Equal(ScopedRetrievalFixture.DocB, hit.Chunk.DocId));
        Assert.Equal("beta text one", hits[0].Chunk.Text);
    }

    [Fact]
    public void Search_ScopedToUnknownDocumentId_ReturnsEmpty()
    {
        var hits = fixture.Store.Search([1f, 0f, 0f], documentIds: ["does-not-exist"]);

        Assert.Empty(hits);
    }

    [Fact]
    public void Search_Unscoped_ReturnsChunksFromBothDocumentsRankedBySimilarity()
    {
        var hits = fixture.Store.Search([1f, 0f, 0f]);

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
        var retriever = new DocumentRetriever(fixture.Embeddings, fixture.Store);
        var callsBefore = fixture.Embeddings.EmbedCallCount;

        var result = await retriever.RetrieveAsync("find alpha", documentIds: [ScopedRetrievalFixture.DocA]);

        Assert.Contains("alpha text one", result.Context);
        Assert.Contains("alpha text two", result.Context);
        Assert.DoesNotContain("beta text one", result.Context);
        Assert.All(result.Sources, source => Assert.Equal(ScopedRetrievalFixture.DocA, source.Chunk.DocId));
        Assert.Equal(callsBefore + 1, fixture.Embeddings.EmbedCallCount);
    }

    [Fact]
    public async Task Chat_WithScope_StreamsAnswerAndTraceCitesOnlyScopedDocument()
    {
        var client = fixture.Factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/chat", new
        {
            sessionId = "s-scoped",
            message = "find alpha",
            documentIds = new[] { ScopedRetrievalFixture.DocA },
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
        var client = fixture.Factory.CreateClient();

        var chatResponse = await client.PostAsJsonAsync("/api/chat", new
        {
            sessionId = "s-unscoped",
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

/// <summary>
/// Shared pgvector container + configured WebApplicationFactory for the scoped
/// retrieval suite, seeded with two documents carrying distinct fake vectors.
/// </summary>
public sealed class ScopedRetrievalFixture : IAsyncLifetime
{
    public const string DocA = "a06doc1";
    public const string DocB = "b06doc1";

    readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("pgvector/pgvector:pg16")
        .Build();

    public FakeChatClient Chat { get; } = new() { Reply = "scoped answer " };
    public FakeEmbeddingClient Embeddings { get; } = new() { DefaultVector = [1f, 0f, 0f] };
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public IVectorStore Store { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Embeddings.Vectors["find alpha"] = [1f, 0f, 0f];
        Embeddings.Vectors["find beta"] = [0f, 1f, 0f];

        await container.StartAsync();

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", container.GetConnectionString());
            builder.UseSetting("Llm:EmbeddingDimensions", "3");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IChatClient>();
                services.AddSingleton<IChatClient>(Chat);
                services.RemoveAll<IEmbeddingClient>();
                services.AddSingleton<IEmbeddingClient>(Embeddings);
            });
        });

        Store = Factory.Services.GetRequiredService<IVectorStore>();
        Store.Add(
        [
            new Chunk(DocA, "alpha.txt", 0, "alpha text one", [1f, 0f, 0f]),
            new Chunk(DocA, "alpha.txt", 1, "alpha text two", [0.9f, 0.1f, 0f]),
        ]);
        Store.Add(
        [
            new Chunk(DocB, "beta.md", 0, "beta text one", [0f, 1f, 0f]),
        ]);
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        await container.DisposeAsync();
    }
}
