namespace RagLab.Documents;

public sealed record IngestionResult(string? Error, string Id = "", string Name = "", int ChunkCount = 0)
{
    public bool Success => Error is null;
}

public interface IDocumentIngestionService
{
    Task<IngestionResult> IngestAsync(IFormFile file);
}
