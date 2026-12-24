using DocAI.Documents;
using DocAI.Search;

namespace DocAI.UnitTests;

[Collection(nameof(EfVectorStoreSessionCollection))]
public sealed class EfVectorStoreIngestLifecycleTests(EfVectorStoreSessionFixture fixture)
{
    [Fact]
    public void Ingest_lifecycle_transitions_queued_processing_ready()
    {
        var store = (ISessionDocumentIngestStore)fixture.CreateStore();
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        const string sessionId = "lifecycle-session";
        var id = store.BeginIngest(sessionId, "life.txt");
        store.MarkProcessing(id);
        store.CompleteIngest(id, [new Chunk(id, "life.txt", 0, "hello", vector)]);

        using var db = fixture.CreateContext();
        var document = db.Documents.Single(existing => existing.Id == id);
        Assert.Equal(IngestStatus.Ready, document.Status);
        Assert.Equal(sessionId, document.SessionId);
        Assert.Null(document.ErrorMessage);
    }

    [Fact]
    public void FailIngest_marks_document_failed_and_clears_chunks()
    {
        var store = (ISessionDocumentIngestStore)fixture.CreateStore();
        const string sessionId = "fail-session";
        var id = store.BeginIngest(sessionId, "clip.mp4");
        store.MarkProcessing(id);
        store.FailIngest(id, "Only .txt and .md files are supported");

        using var db = fixture.CreateContext();
        var document = db.Documents.Single(existing => existing.Id == id);
        Assert.Equal(IngestStatus.Failed, document.Status);
        Assert.Equal("Only .txt and .md files are supported", document.ErrorMessage);
        Assert.Empty(db.Chunks.Where(chunk => chunk.DocumentId == id));
    }
}