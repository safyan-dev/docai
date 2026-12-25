using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using DocAI.Data;
using DocAI.Llm;

namespace DocAI.Memory;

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

    public void EnsureTitle(string sessionId, string prompt)
    {
        var derived = SessionTitle.FromPrompt(prompt);
        if (derived.Length == 0) return;

        lock (loadLock)
        {
            using var db = dbFactory.CreateDbContext();
            var entity = db.ChatSessions.Find(sessionId);
            if (entity is null)
            {
                db.ChatSessions.Add(new ChatSessionEntity { Id = sessionId, Summary = "", Title = derived, CreatedAt = DateTime.UtcNow });
            }
            else if (string.IsNullOrWhiteSpace(entity.Title))
            {
                entity.Title = derived;
            }
            else
            {
                return;
            }

            db.SaveChanges();
        }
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
        var title = sessionEntity?.Title ?? "";
        if (string.IsNullOrWhiteSpace(title))
        {
            // Sidebar name: derived once from the first user prompt, never from the hash id.
            var firstUser = session.Turns.FirstOrDefault(turn => turn.Role == "user");
            title = SessionTitle.FromPrompt(firstUser?.Content);
        }

        if (sessionEntity is null)
            db.ChatSessions.Add(new ChatSessionEntity { Id = sessionId, Summary = session.Summary, Title = title, CreatedAt = DateTime.UtcNow });
        else
        {
            sessionEntity.Summary = session.Summary;
            sessionEntity.Title = title;
        }

        db.SaveChanges();
        transaction.Commit();
    }
}
