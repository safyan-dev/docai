using DocAI.Llm;
using DocAI.Memory;

namespace DocAI.Rag;

public interface IPromptBuilder
{
    IReadOnlyList<ChatMessage> Build(ConversationSession session, RetrievalResult retrieval, string question);
}
