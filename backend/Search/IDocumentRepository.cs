using DocAI.Documents;

namespace DocAI.Search;

/// <summary>Document CRUD: upload, list, inspect and remove documents.</summary>
public interface IDocumentRepository
{
    string Add(string sessionId, IEnumerable<Chunk> chunks);

    IReadOnlyList<DocumentInfo> GetDocuments();

    IReadOnlyList<DocumentInfo> GetDocuments(string sessionId);

    IReadOnlyList<SessionDocumentStatus> GetSessionDocuments(string sessionId);

    DocumentChunks? GetChunks(string docId);

    void Remove(string docId);

    IReadOnlyList<string> GetReadyDocumentIds(string sessionId);
}
