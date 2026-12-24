namespace DocAI.Data;

/// <summary>Persisted markdown deliverable for a legacy run and/or a session report.</summary>
public sealed class DeliverableEntity
{
    public long Id { get; set; }
    public string? RunId { get; set; }
    public string? ReportId { get; set; }
    public string? SessionId { get; set; }
    public string? MessageId { get; set; }
    public string Title { get; set; } = "";
    public string Format { get; set; } = "";
    public string ContentMd { get; set; } = "";
    public string ReferencesJson { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
