namespace DocAI.Memory;

public sealed record SessionSummary(string Id, string Title, string Summary, DateTime CreatedAt);

public sealed record SessionMessageDto(string Role, string Content);

public sealed record SessionDetail(
    string Id,
    string Title,
    string Summary,
    DateTime CreatedAt,
    IReadOnlyList<SessionMessageDto> Messages,
    IReadOnlyList<string> DocumentIds);

public interface IChatSessionRepository
{
    IReadOnlyList<SessionSummary> List();

    string Create();

    SessionDetail? GetDetail(string sessionId);
}