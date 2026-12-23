namespace RagLab.Data;

/// <summary>The persisted deliverable of a completed run (T-20). One row per run.</summary>
public sealed class DeliverableEntity
{
    public long Id { get; set; }
    public string RunId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Format { get; set; } = "";
    public string ContentMd { get; set; } = "";
    public string ReferencesJson { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
