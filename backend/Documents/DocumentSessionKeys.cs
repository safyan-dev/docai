namespace DocAI.Documents;

/// <summary>Well-known session ids used until session-scoped ingest (Task 2+) wires real chat sessions.</summary>
public static class DocumentSessionKeys
{
    /// <summary>Placeholder for synchronous /api/docs uploads before per-session ingest lands.</summary>
    public const string UnscopedUpload = "__unscoped_upload__";
}