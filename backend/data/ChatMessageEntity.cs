namespace RagLab.Data;

public sealed class ChatMessageEntity
{
    public long Id { get; set; }
    public string SessionId { get; set; } = "";
    public ChatSessionEntity Session { get; set; } = null!;
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
