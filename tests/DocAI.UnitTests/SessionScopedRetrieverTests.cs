using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Rag;
using DocAI.Search;

namespace DocAI.UnitTests;

public sealed class SessionScopedRetrieverTests
{
    [Fact]
    public async Task Retrieve_defaults_to_ready_documents_in_session_only()
    {
        var embeddings = new FakeEmbeddingClient { DefaultVector = [1f, 0f] };
        var store = new SearchMemoryVectorStore();
        store.Add("session-a", [new Chunk("a1", "a.txt", 0, "alpha", [1f, 0f])]);
        store.Add("session-b", [new Chunk("b1", "b.txt", 0, "beta", [0f, 1f])]);

        var retriever = new DocumentRetriever(embeddings, store);
        var result = await retriever.RetrieveAsync("session-a", "alpha?");

        Assert.Contains("alpha", result.Context);
        Assert.DoesNotContain("beta", result.Context);
        Assert.All(result.Sources, source => Assert.Equal("a1", source.Chunk.DocId));
    }

    [Fact]
    public async Task Retrieve_excludes_non_ready_documents_in_session()
    {
        var store = new SearchMemoryVectorStore();
        var queuedId = store.BeginIngest("session-x", "pending.txt");
        store.MarkProcessing(queuedId);
        store.Add("session-x", [new Chunk("ready1", "ready.txt", 0, "ready text", [1f, 0f])]);

        var ids = store.GetReadyDocumentIds("session-x");
        Assert.Single(ids);
        Assert.Equal("ready1", ids[0]);
    }
}