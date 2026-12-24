using DocAI.Documents;

namespace DocAI.Data;

public sealed class DocumentEntity
{
    public string Id { get; set; } = "";
    public string SessionId { get; set; } = "";
    public ChatSessionEntity Session { get; set; } = null!;
    public string Name { get; set; } = "";
    public IngestStatus Status { get; set; } = IngestStatus.Queued;
    public string? ErrorMessage { get; set; }
    public DateTime StatusUpdatedAt { get; set; }
    public DateTime UploadedAt { get; set; }
    public List<ChunkEntity> Chunks { get; set; } = [];
}