namespace DocAI.Memory;

public interface IConversationCompactor
{
    Task CompactAsync(ConversationSession session, CancellationToken cancellationToken = default);
}
