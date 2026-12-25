namespace DocAI.Memory;

public interface ISessionStore
{
    ConversationSession Get(string sessionId);

    /// <summary>Derives the sidebar title from the prompt when the session has none yet.</summary>
    void EnsureTitle(string sessionId, string prompt);
}
