namespace DocAI.Documents;

/// <summary>Lightweight ingest input for orchestration (one file per instance).
/// Error is set when extraction failed before chunking; the orchestrator fails the document with it.</summary>
public sealed record IngestFile(string FileName, string Text, string? Error = null);