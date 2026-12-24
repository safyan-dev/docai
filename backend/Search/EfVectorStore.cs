using Microsoft.EntityFrameworkCore;
using Pgvector;
using Pgvector.EntityFrameworkCore;
using DocAI.Data;
using DocAI.Documents;

namespace DocAI.Search;

public sealed class EfVectorStore(IDbContextFactory<RagDbContext> dbFactory) : IVectorStore, ISessionDocumentIngestStore
{
    public string Add(string sessionId, IEnumerable<Chunk> chunks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        var items = chunks.ToList();
        if (items.Count == 0) return "";

        using var db = dbFactory.CreateDbContext();
        using var transaction = db.Database.BeginTransaction();

        var name = items[0].DocName;
        var now = DateTime.UtcNow;
        EnsureSession(db, sessionId);

        var document = db.Documents.FirstOrDefault(existing =>
            existing.SessionId == sessionId && existing.Name == name);
        if (document is null)
        {
            var documentCount = db.Documents.Count(existing => existing.SessionId == sessionId);
            if (documentCount >= SessionDocumentLimits.MaxDocumentsPerSession)
                throw new SessionDocumentCapExceededException(sessionId);

            document = new DocumentEntity
            {
                Id = items[0].DocId,
                SessionId = sessionId,
                Name = name,
                Status = IngestStatus.Ready,
                StatusUpdatedAt = now,
                UploadedAt = now
            };
            db.Documents.Add(document);
        }
        else
        {
            document.UploadedAt = now;
            document.Status = IngestStatus.Ready;
            document.StatusUpdatedAt = now;
            document.ErrorMessage = null;
            db.Chunks.RemoveRange(db.Chunks.Where(chunk => chunk.DocumentId == document.Id));
            db.SaveChanges();
        }

        db.Chunks.AddRange(items.Select(chunk => new ChunkEntity
        {
            DocumentId = document.Id,
            ChunkIndex = chunk.ChunkIndex,
            Text = chunk.Text,
            Embedding = new Vector(chunk.Vec)
        }));

        db.SaveChanges();
        transaction.Commit();
        return document.Id;
    }

    public IReadOnlyList<DocumentInfo> GetDocuments() => QueryDocuments(query: db => db.Documents);

    public IReadOnlyList<DocumentInfo> GetDocuments(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return QueryDocuments(query: db => db.Documents.Where(document => document.SessionId == sessionId));
    }

    public IReadOnlyList<SessionDocumentStatus> GetSessionDocuments(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var db = dbFactory.CreateDbContext();
        return db.Documents
            .AsNoTracking()
            .Where(document => document.SessionId == sessionId)
            .OrderByDescending(document => document.UploadedAt)
            .Select(document => new SessionDocumentStatus(
                document.Id,
                document.Name,
                document.Chunks.Count,
                document.UploadedAt,
                document.Status,
                document.ErrorMessage))
            .ToList();
    }

    public DocumentChunks? GetChunks(string docId)
    {
        using var db = dbFactory.CreateDbContext();
        var document = db.Documents
            .AsNoTracking()
            .Where(existing => existing.Id == docId)
            .Select(existing => new { existing.Id, existing.Name, existing.UploadedAt })
            .FirstOrDefault();
        if (document is null) return null;

        var chunks = db.Chunks
            .AsNoTracking()
            .Where(chunk => chunk.DocumentId == docId)
            .OrderBy(chunk => chunk.ChunkIndex)
            .Select(chunk => new { chunk.ChunkIndex, chunk.Text })
            .ToList()
            .Select(chunk => new ChunkInfo(chunk.ChunkIndex, chunk.Text))
            .ToList();

        return new DocumentChunks(document.Id, document.Name, document.UploadedAt, chunks);
    }

    public void Remove(string docId)
    {
        using var db = dbFactory.CreateDbContext();
        var document = db.Documents.Find(docId);
        if (document is null) return;

        db.Documents.Remove(document);
        db.SaveChanges();
    }

    public IReadOnlyList<string> GetReadyDocumentIds(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        using var db = dbFactory.CreateDbContext();
        return db.Documents
            .AsNoTracking()
            .Where(document => document.SessionId == sessionId && document.Status == IngestStatus.Ready)
            .Select(document => document.Id)
            .ToList();
    }

    public IReadOnlyList<RetrievedChunk> Search(float[] query, int k = 4, IReadOnlyCollection<string>? documentIds = null)
    {
        using var db = dbFactory.CreateDbContext();
        var vector = new Vector(query);

        var chunks = db.Chunks.AsNoTracking();
        if (documentIds is { Count: > 0 })
            chunks = chunks.Where(chunk => documentIds.Contains(chunk.DocumentId));

        var rows = chunks
            .Select(chunk => new
            {
                chunk.DocumentId,
                DocumentName = chunk.Document.Name,
                chunk.ChunkIndex,
                chunk.Text,
                chunk.Embedding,
                Distance = chunk.Embedding.CosineDistance(vector)
            })
            .OrderBy(row => row.Distance)
            .Take(k)
            .ToList();

        return rows
            .Select(row => new RetrievedChunk(
                new Chunk(row.DocumentId, row.DocumentName, row.ChunkIndex, row.Text, row.Embedding.ToArray()),
                (float)(1 - row.Distance)))
            .ToList();
    }

    public string BeginIngest(string sessionId, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        using var db = dbFactory.CreateDbContext();
        EnsureSession(db, sessionId);

        var existing = db.Documents.FirstOrDefault(document =>
            document.SessionId == sessionId && document.Name == fileName);
        if (existing is null)
        {
            var count = db.Documents.Count(document => document.SessionId == sessionId);
            if (count >= SessionDocumentLimits.MaxDocumentsPerSession)
                throw new SessionDocumentCapExceededException(sessionId);
        }

        var now = DateTime.UtcNow;
        if (existing is not null)
        {
            existing.Status = IngestStatus.Queued;
            existing.ErrorMessage = null;
            existing.StatusUpdatedAt = now;
            db.Chunks.RemoveRange(db.Chunks.Where(chunk => chunk.DocumentId == existing.Id));
            db.SaveChanges();
            return existing.Id;
        }

        var id = Guid.NewGuid().ToString("N")[..8];
        db.Documents.Add(new DocumentEntity
        {
            Id = id,
            SessionId = sessionId,
            Name = fileName,
            Status = IngestStatus.Queued,
            StatusUpdatedAt = now,
            UploadedAt = now
        });
        db.SaveChanges();
        return id;
    }

    public void MarkProcessing(string documentId)
    {
        using var db = dbFactory.CreateDbContext();
        var document = db.Documents.Find(documentId) ?? throw new InvalidOperationException($"document {documentId} not found");
        document.Status = IngestStatus.Processing;
        document.StatusUpdatedAt = DateTime.UtcNow;
        document.ErrorMessage = null;
        db.SaveChanges();
    }

    public void CompleteIngest(string documentId, IEnumerable<Chunk> chunks)
    {
        var items = chunks.ToList();
        using var db = dbFactory.CreateDbContext();
        using var transaction = db.Database.BeginTransaction();
        var document = db.Documents.Find(documentId) ?? throw new InvalidOperationException($"document {documentId} not found");
        db.Chunks.RemoveRange(db.Chunks.Where(chunk => chunk.DocumentId == documentId));
        db.Chunks.AddRange(items.Select(chunk => new ChunkEntity
        {
            DocumentId = documentId,
            ChunkIndex = chunk.ChunkIndex,
            Text = chunk.Text,
            Embedding = new Vector(chunk.Vec)
        }));
        var now = DateTime.UtcNow;
        document.Status = IngestStatus.Ready;
        document.StatusUpdatedAt = now;
        document.UploadedAt = now;
        document.ErrorMessage = null;
        db.SaveChanges();
        transaction.Commit();
    }

    public void FailIngest(string documentId, string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        using var db = dbFactory.CreateDbContext();
        var document = db.Documents.Find(documentId) ?? throw new InvalidOperationException($"document {documentId} not found");
        document.Status = IngestStatus.Failed;
        document.ErrorMessage = error;
        document.StatusUpdatedAt = DateTime.UtcNow;
        db.Chunks.RemoveRange(db.Chunks.Where(chunk => chunk.DocumentId == documentId));
        db.SaveChanges();
    }

    IReadOnlyList<DocumentInfo> QueryDocuments(Func<RagDbContext, IQueryable<DocumentEntity>> query)
    {
        using var db = dbFactory.CreateDbContext();
        return query(db)
            .AsNoTracking()
            .OrderByDescending(document => document.UploadedAt)
            .Select(document => new DocumentInfo(
                document.Id,
                document.Name,
                document.Chunks.Count,
                document.UploadedAt))
            .ToList();
    }

    static void EnsureSession(RagDbContext db, string sessionId)
    {
        if (db.ChatSessions.Any(session => session.Id == sessionId)) return;

        db.ChatSessions.Add(new ChatSessionEntity
        {
            Id = sessionId,
            Summary = "",
            CreatedAt = DateTime.UtcNow
        });
        db.SaveChanges();
    }
}