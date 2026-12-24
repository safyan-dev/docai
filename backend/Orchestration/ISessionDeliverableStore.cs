namespace DocAI.Orchestration;

public sealed record SessionDeliverableRecord(
    string ReportId,
    string SessionId,
    string? MessageId,
    string Title,
    string Format,
    string ContentMd,
    string ReferencesJson,
    DateTimeOffset CreatedAtUtc);

public interface ISessionDeliverableStore
{
    Task<SessionDeliverableRecord> SaveAsync(SessionDeliverableRecord deliverable, CancellationToken cancellationToken = default);

    Task<SessionDeliverableRecord?> GetByReportIdAsync(string reportId, CancellationToken cancellationToken = default);

    Task<SessionDeliverableRecord?> GetLatestAsync(
        string sessionId,
        string? messageId = null,
        CancellationToken cancellationToken = default);
}