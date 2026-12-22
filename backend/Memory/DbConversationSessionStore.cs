using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using RagLab.Data;
using RagLab.Llm;

namespace RagLab.Memory;

/// <summary>
/// DB-backed session store: sessions are loaded from chat_sessions/chat_messages on
/// first access and every mutation of the live ConversationSession is persisted back
/// with a full state replace (turns + summary), so sessions survive restarts.
/// </summary>
public sealed class DbConversationSessionStore(IDbContextFactory<RagDbContext> dbFactory) : ISessionStore
{
    readonly ConcurrentDictionary<string, ConversationSession> cache = [];
    readonly object loadLock = new();

    public ConversationSession Get(string sessionId)
    {
        if (cache.TryGetValue(sessionId, out var cached)) return cached;

        lock (loadLock)
        {
            if (cache.TryGetValue(sessionId, out cached)) return cached;

            var session = Load(sessionId);
            cache[sessionId] = session;
            return session;
        }
    }

    ConversationSession Load(string sessionId)
    {
        using var db = dbFactory.CreateDbContext();

        var sessionEntity = db.ChatSessions.Find(sessionId);
        if (sessionEntity is null)
        {
            sessionEntity = new ChatSessionEntity { Id = sessionId, Summary = "", CreatedAt = DateTime.UtcNow };
            db.ChatSessions.Add(sessionEntity);
            db.SaveChanges();
        }

        var rows = db.ChatMessages
            .AsNoTracking()
            .Where(message => message.SessionId == sessionId)
            .OrderBy(message => message.Id)
            .Select(message => new { message.Role, message.Content })
            .ToList();

        var session = new ConversationSession();
        foreach (var row in rows) session.AddTurn(row.Role, row.Content);
        session.Summary = sessionEntity.Summary;

        // Attach the persistence hook only after hydration so loading does not write back.
        session.Changed = () => Persist(sessionId, session);
        return session;
    }

    void Persist(string sessionId, ConversationSession session)
    {
        using var db = dbFactory.CreateDbContext();
        using var transaction = db.Database.BeginTransaction();

        db.ChatMessages.RemoveRange(db.ChatMessages.Where(message => message.SessionId == sessionId));
        db.ChatMessages.AddRange(session.Turns.Select(turn => new ChatMessageEntity
        {
            SessionId = sessionId,
            Role = turn.Role,
            Content = turn.Content,
            CreatedAt = DateTime.UtcNow
        }));

        var sessionEntity = db.ChatSessions.Find(sessionId);
        if (sessionEntity is null)
            db.ChatSessions.Add(new ChatSessionEntity { Id = sessionId, Summary = session.Summary, CreatedAt = DateTime.UtcNow });
        else
            sessionEntity.Summary = session.Summary;

        db.SaveChanges();
        transaction.Commit();
    }
}
