using DocAI.Documents;

namespace DocAI.Search;

public sealed record SessionDocumentStatus(
    string Id,
    string Name,
    int Chunks,
    DateTime UploadedAt,
    IngestStatus Status,
    string? ErrorMessage);