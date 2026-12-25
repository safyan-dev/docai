using Microsoft.EntityFrameworkCore;
using DocAI.Data;

namespace DocAI.Memory;

public sealed class DbChatSessionRepository(IDbContextFactory<RagDbContext> dbFactory) : IChatSessionRepository
{
    public IReadOnlyList<SessionSummary> List()
    {
        using var db = dbFactory.CreateDbContext();
        return db.ChatSessions
            .AsNoTracking()
            .OrderByDescending(session => session.CreatedAt)
            .Select(session => new SessionSummary(session.Id, session.Title, session.Summary, session.CreatedAt))
            .ToList();
    }

    public string Create()
    {
        var id = Guid.NewGuid().ToString("N");
        using var db = dbFactory.CreateDbContext();
        db.ChatSessions.Add(new ChatSessionEntity
        {
            Id = id,
            Summary = "",
            Title = "",
            CreatedAt = DateTime.UtcNow,
        });
        db.SaveChanges();
        return id;
    }

    public SessionDetail? GetDetail(string sessionId)
    {
        using var db = dbFactory.CreateDbContext();
        var session = db.ChatSessions.AsNoTracking().SingleOrDefault(row => row.Id == sessionId);
        if (session is null) return null;

        var messages = db.ChatMessages
            .AsNoTracking()
            .Where(message => message.SessionId == sessionId)
            .OrderBy(message => message.Id)
            .Select(message => new SessionMessageDto(message.Role, message.Content))
            .ToList();

        var documentIds = db.Documents
            .AsNoTracking()
            .Where(document => document.SessionId == sessionId)
            .OrderByDescending(document => document.UploadedAt)
            .Select(document => document.Id)
            .ToList();

        return new SessionDetail(session.Id, session.Title, session.Summary, session.CreatedAt, messages, documentIds);
    }
}