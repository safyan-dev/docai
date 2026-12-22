using RagLab.Llm;

namespace RagLab.Memory;

public sealed class ConversationSession
{
    readonly List<ChatMessage> turns = [];
    string summary = "";

    public IReadOnlyList<ChatMessage> Turns => turns;

    public string Summary
    {
        get => summary;
        set { summary = value; OnChanged(); }
    }

    public int TurnCount => turns.Count;

    // Persistence hook: a store that owns this session subscribes to mutation events
    // (turn append/remove, summary change) and persists the session state.
    internal Action? Changed { get; set; }

    public void AddTurn(string role, string content)
    {
        turns.Add(new ChatMessage(role, content));
        OnChanged();
    }

    public IReadOnlyList<ChatMessage> TakeOldest(int count)
    {
        var oldest = turns.Take(count).ToList();
        turns.RemoveRange(0, oldest.Count);
        OnChanged();
        return oldest;
    }

    void OnChanged() => Changed?.Invoke();
}
