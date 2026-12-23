namespace DocAI.Memory;

public interface ISessionStore
{
    ConversationSession Get(string sessionId);
}
