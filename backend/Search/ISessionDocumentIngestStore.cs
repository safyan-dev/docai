using DocAI.Documents;

namespace DocAI.Search;

/// <summary>Session document rows with ingest lifecycle updates (queued → processing → ready/failed).</summary>
public interface ISessionDocumentIngestStore
{
    string BeginIngest(string sessionId, string fileName);

    void MarkProcessing(string documentId);

    void CompleteIngest(string documentId, IEnumerable<Chunk> chunks);

    void FailIngest(string documentId, string error);
}