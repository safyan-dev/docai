namespace DocAI.Documents;

/// <summary>Lightweight ingest input for orchestration (one file per instance).</summary>
public sealed record IngestFile(string FileName, string Text);