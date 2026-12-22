namespace RagLab.Llm;

public sealed record ChatCompletion(string Content, IReadOnlyList<ChatToolCall>? ToolCalls = null);
