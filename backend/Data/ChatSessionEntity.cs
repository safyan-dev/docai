namespace DocAI.Data;

public sealed class ChatSessionEntity
{
    public string Id { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public List<ChatMessageEntity> Messages { get; set; } = [];
    public List<DocumentEntity> Documents { get; set; } = [];
}
