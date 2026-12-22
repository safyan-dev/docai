using RagLab.Documents;
using RagLab.Search;

namespace RagLab.Contracts;

/// <summary>
/// In-memory <see cref="IVectorStore"/> fake mirroring EfVectorStore semantics:
/// documents are keyed by name (re-adding a name replaces its chunks and refreshes
/// UploadedAt), and Search ranks all stored chunks by cosine similarity.
/// </summary>
public sealed class SearchMemoryVectorStore : IVectorStore
{
    sealed class StoredDocument(DocumentInfo info)
    {
        public DocumentInfo Info = info;
        public List<Chunk> Chunks = [];
    }

    readonly List<StoredDocument> documents = [];

    public string Add(IEnumerable<Chunk> chunks)
    {
        var items = chunks.ToList();
        if (items.Count == 0) return "";

        var name = items[0].DocName;
        documents.RemoveAll(doc => doc.Info.Name == name);
        var info = new DocumentInfo(items[0].DocId, name, items.Count, DateTime.UtcNow);
        documents.Add(new StoredDocument(info) { Chunks = items });
        return info.Id;
    }

    public IReadOnlyList<DocumentInfo> GetDocuments() =>
        documents.OrderByDescending(doc => doc.Info.UploadedAt).Select(doc => doc.Info).ToList();

    public DocumentChunks? GetChunks(string docId)
    {
        var document = documents.FirstOrDefault(doc => doc.Info.Id == docId);
        if (document is null) return null;

        return new DocumentChunks(
            document.Info.Id,
            document.Info.Name,
            document.Info.UploadedAt,
            document.Chunks
                .OrderBy(chunk => chunk.ChunkIndex)
                .Select(chunk => new ChunkInfo(chunk.ChunkIndex, chunk.Text))
                .ToList());
    }

    public void Remove(string docId) => documents.RemoveAll(doc => doc.Info.Id == docId);

    public IReadOnlyList<RetrievedChunk> Search(float[] query, int k = 4, IReadOnlyCollection<string>? documentIds = null)
    {
        return documents
            .SelectMany(doc => doc.Chunks)
            .Where(chunk => documentIds is not { Count: > 0 } || documentIds.Contains(chunk.DocId))
            .Select(chunk => new { Chunk = chunk, Score = Cosine(query, chunk.Vec) })
            .OrderByDescending(row => row.Score)
            .Take(k)
            .Select(row => new RetrievedChunk(row.Chunk, row.Score))
            .ToList();
    }

    static float Cosine(float[] a, float[] b)
    {
        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        return (float)(dot / (Math.Sqrt(normA) * Math.Sqrt(normB)));
    }
}
