namespace DocAI.Documents;

/// <summary>Per-document ingest lifecycle for session-scoped uploads.</summary>
public enum IngestStatus
{
    Queued,
    Processing,
    Ready,
    Failed,
}