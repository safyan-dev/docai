using DocAI.Documents;
using DocAI.Search;

namespace DocAI.UnitTests;

[Collection(nameof(EfVectorStoreSessionCollection))]
public sealed class DocumentSessionStoreTests(EfVectorStoreSessionFixture fixture)
{
    static IEnumerable<Chunk> Chunks(string docId, string name) =>
    [
        new Chunk(docId, name, 0, "sample text for chunk zero", Enumerable.Repeat(0.1f, 768).ToArray())
    ];

    [Fact]
    public void GetDocuments_rejects_blank_session_id()
    {
        var store = fixture.CreateStore();
        Assert.Throws<ArgumentException>(() => store.GetDocuments("  "));
    }

    [Fact]
    public void GetDocuments_unknown_session_returns_empty_list()
    {
        Assert.Empty(fixture.CreateStore().GetDocuments("missing-session"));
    }

    [Fact]
    public void Add_empty_chunk_list_returns_empty_id_without_counting_toward_cap()
    {
        const string sessionId = "empty-chunk-session";
        var store = fixture.CreateStore();
        Assert.Equal("", store.Add(sessionId, []));
        Assert.Empty(store.GetDocuments(sessionId));
    }

    [Fact]
    public void GetDocuments_lists_only_requested_session()
    {
        const string sessionA = "session-a";
        const string sessionB = "session-b";
        var store = fixture.CreateStore();

        store.Add(sessionA, Chunks("session-a-doc-1", "a-one.txt"));
        store.Add(sessionB, Chunks("session-b-doc-1", "b-one.txt"));

        var listA = store.GetDocuments(sessionA);
        var listB = store.GetDocuments(sessionB);

        Assert.Single(listA);
        Assert.Equal("a-one.txt", listA[0].Name);
        Assert.Single(listB);
        Assert.Equal("b-one.txt", listB[0].Name);
    }

    [Fact]
    public void Add_sixth_distinct_document_in_session_throws_cap_exception()
    {
        const string sessionId = "cap-session";
        var store = fixture.CreateStore();

        for (var i = 0; i < SessionDocumentLimits.MaxDocumentsPerSession; i++)
            store.Add(sessionId, Chunks($"cap-session-doc-{i}", $"file{i}.txt"));

        var ex = Assert.Throws<SessionDocumentCapExceededException>(() =>
            store.Add(sessionId, Chunks("cap-session-doc-5", "file5.txt")));

        Assert.Equal(sessionId, ex.SessionId);
        Assert.Equal(SessionDocumentCapExceededException.ErrorMessage, ex.Message);
    }

    [Fact]
    public void Add_replaces_same_name_in_session_without_triggering_cap()
    {
        const string sessionId = "replace-session";
        var store = fixture.CreateStore();

        for (var i = 0; i < SessionDocumentLimits.MaxDocumentsPerSession; i++)
            store.Add(sessionId, Chunks($"replace-session-doc-{i}", $"file{i}.txt"));

        var id = store.Add(sessionId, Chunks("replace-session-doc-0-v2", "file0.txt"));

        Assert.Equal(SessionDocumentLimits.MaxDocumentsPerSession, store.GetDocuments(sessionId).Count);
        Assert.Contains(store.GetDocuments(sessionId), document => document.Id == id && document.Name == "file0.txt");
    }
}