using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Search;
using Xunit;

namespace DocAI.UnitTests;

/// <summary>
/// T-06: verifies the IVectorSearch scope parameter is honored by the in-memory fake —
/// a scoped search only returns chunks from the requested document ids, an unknown
/// scope returns nothing, and an absent scope still spans all documents.
/// </summary>
public sealed class ScopedVectorSearchTests
{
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

    [Fact]
    public void Search_ScopedToSingleDocument_ReturnsOnlyThatDocumentsChunksOrderedBySimilarity()
    {
        var store = CreateStore();

        var hits = store.Search([1f, 0f], documentIds: ["doc1"]);

        Assert.Equal(["alpha chunk", "alpha beta chunk"], hits.Select(hit => hit.Chunk.Text).ToList());
        Assert.All(hits, hit => Assert.Equal("doc1", hit.Chunk.DocId));
        Assert.True(hits[0].Score > hits[1].Score);
    }

    [Fact]
    public void Search_ScopedToOtherDocument_ReturnsOnlyThatDocumentsChunks()
    {
        var store = CreateStore();

        var hits = store.Search([1f, 0f], documentIds: ["doc2"]);

        var hit = Assert.Single(hits);
        Assert.Equal("doc2", hit.Chunk.DocId);
        Assert.Equal("unrelated chunk", hit.Chunk.Text);
    }

    [Fact]
    public void Search_ScopedToUnknownDocumentId_ReturnsEmpty()
    {
        var store = CreateStore();

        Assert.Empty(store.Search([1f, 0f], documentIds: ["missing"]));
    }

    [Fact]
    public void Search_WithoutScope_ReturnsAllDocumentsRankedBySimilarity()
    {
        var store = CreateStore();

        var hits = store.Search([1f, 0f]);

        Assert.Equal(
            ["alpha chunk", "alpha beta chunk", "unrelated chunk"],
            hits.Select(hit => hit.Chunk.Text).ToList());
    }
}
