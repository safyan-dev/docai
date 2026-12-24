using DocAI.Documents;
using DocAI.Search;

namespace DocAI.Contracts;

/// <summary>
/// In-memory <see cref="IVectorStore"/> fake mirroring EfVectorStore semantics:
/// documents are keyed by session + name, capped per session, and Search ranks stored chunks.
/// </summary>
public sealed class SearchMemoryVectorStore : IVectorStore, ISessionDocumentIngestStore
{
    sealed class StoredDocument(string sessionId, DocumentInfo info)
    {
        public string SessionId = sessionId;
        public DocumentInfo Info = info;
        public IngestStatus Status = IngestStatus.Ready;
        public string? Error;
        public List<Chunk> Chunks = [];
    }

    readonly List<StoredDocument> documents = [];

    public string Add(string sessionId, IEnumerable<Chunk> chunks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var items = chunks.ToList();
        if (items.Count == 0) return "";

        var name = items[0].DocName;
        var existing = documents.Find(doc => doc.SessionId == sessionId && doc.Info.Name == name);
        if (existing is null)
        {
            var existingCount = documents.Count(doc => doc.SessionId == sessionId);
            if (existingCount >= SessionDocumentLimits.MaxDocumentsPerSession)
                throw new SessionDocumentCapExceededException(sessionId);
        }
        else
        {
            documents.Remove(existing);
        }

        var info = new DocumentInfo(items[0].DocId, name, items.Count, DateTime.UtcNow);
        documents.Add(new StoredDocument(sessionId, info) { Chunks = items });
        return info.Id;
    }

    public IReadOnlyList<DocumentInfo> GetDocuments() =>
        documents.OrderByDescending(doc => doc.Info.UploadedAt).Select(doc => doc.Info).ToList();

    public IReadOnlyList<DocumentInfo> GetDocuments(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return documents
            .Where(doc => doc.SessionId == sessionId)
            .OrderByDescending(doc => doc.Info.UploadedAt)
            .Select(doc => doc.Info)
            .ToList();
    }

    public IReadOnlyList<SessionDocumentStatus> GetSessionDocuments(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return documents
            .Where(doc => doc.SessionId == sessionId)
            .OrderByDescending(doc => doc.Info.UploadedAt)
            .Select(doc => new SessionDocumentStatus(
                doc.Info.Id,
                doc.Info.Name,
                doc.Chunks.Count,
                doc.Info.UploadedAt,
                doc.Status,
                doc.Error))
            .ToList();
    }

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

    public IReadOnlyList<string> GetReadyDocumentIds(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return documents
            .Where(doc => doc.SessionId == sessionId && doc.Status == IngestStatus.Ready)
            .Select(doc => doc.Info.Id)
            .ToList();
    }

    public string BeginIngest(string sessionId, string fileName)
    {
        var existing = documents.Find(doc => doc.SessionId == sessionId && doc.Info.Name == fileName);
        if (existing is null)
        {
            var count = documents.Count(doc => doc.SessionId == sessionId);
            if (count >= SessionDocumentLimits.MaxDocumentsPerSession)
                throw new SessionDocumentCapExceededException(sessionId);
        }
        else
        {
            documents.Remove(existing);
        }

        var id = Guid.NewGuid().ToString("N")[..8];
        documents.Add(new StoredDocument(sessionId, new DocumentInfo(id, fileName, 0, DateTime.UtcNow))
        {
            Status = IngestStatus.Queued
        });
        return id;
    }

    public void MarkProcessing(string documentId)
    {
        var document = documents.First(doc => doc.Info.Id == documentId);
        document.Status = IngestStatus.Processing;
    }

    public void CompleteIngest(string documentId, IEnumerable<Chunk> chunks)
    {
        var items = chunks.ToList();
        var document = documents.First(doc => doc.Info.Id == documentId);
        document.Chunks = items;
        document.Info = document.Info with { Chunks = items.Count, UploadedAt = DateTime.UtcNow };
        document.Status = IngestStatus.Ready;
        document.Error = null;
    }

    public void FailIngest(string documentId, string error)
    {
        var document = documents.First(doc => doc.Info.Id == documentId);
        document.Status = IngestStatus.Failed;
        document.Error = error;
        document.Chunks = [];
        document.Info = document.Info with { Chunks = 0 };
    }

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