using RagLab.Documents;

namespace RagLab.Search;

/// <summary>Document CRUD: upload, list, inspect and remove documents.</summary>
public interface IDocumentRepository
{
    string Add(IEnumerable<Chunk> chunks);

    IReadOnlyList<DocumentInfo> GetDocuments();

    DocumentChunks? GetChunks(string docId);

    void Remove(string docId);
}
