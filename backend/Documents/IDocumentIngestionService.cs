using DocAI.Guardrails;

namespace DocAI.Documents;

public sealed record IngestionResult(string? Error, string Id = "", string Name = "", int ChunkCount = 0)
{
    public bool Success => Error is null;

    public IngestStatus Status => Error is null ? IngestStatus.Ready : IngestStatus.Failed;

    /// <summary>
    /// T-22: prompt-injection findings from scanning the document text at ingest. Attached to
    /// the result only (no schema change); GET /api/docs keeps its existing shape.
    /// </summary>
    public IReadOnlyList<InjectionFinding> InjectionFindings { get; init; } = [];
}

public interface IDocumentIngestionService
{
    Task<IngestionResult> IngestAsync(IFormFile file, string sessionId);

    Task<IReadOnlyList<IngestionResult>> IngestBatchAsync(
        string sessionId,
        IReadOnlyList<IFormFile> files,
        CancellationToken cancellationToken = default);
}
