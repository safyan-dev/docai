using RagLab.Contracts;
using RagLab.Llm;
using RagLab.Memory;

namespace RagLab.UnitTests;

/// <summary>
/// Decorates the shared <see cref="FakeChatClient"/> so non-streaming
/// <see cref="IChatClient.CompleteAsync"/> calls are counted too (the base fake
/// only counts streaming calls).
/// </summary>
sealed class CountingChatClient : IChatClient
{
    readonly FakeChatClient inner = new();

    public string Reply
    {
        get => inner.Reply;
        set => inner.Reply = value;
    }

    public int CompleteCallCount;

    public IReadOnlyList<ChatMessage> LastRequest => inner.LastStreamRequest;

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
    {
        CompleteCallCount++;
        return inner.CompleteAsync(messages, cancellationToken);
    }

    public Task<ChatCompletion> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        bool jsonMode,
        CancellationToken cancellationToken = default)
    {
        CompleteCallCount++;
        return inner.CompleteAsync(messages, tools, jsonMode, cancellationToken);
    }

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        => inner.StreamAsync(messages, cancellationToken);

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ChatTool>? tools, CancellationToken cancellationToken = default)
        => inner.StreamAsync(messages, tools, cancellationToken);
}

public sealed class ConversationSessionTests
{
    [Fact]
    public void AddTurn_AppendsInOrder()
    {
        var session = new ConversationSession();

        session.AddTurn("user", "t1");
        session.AddTurn("assistant", "t2");
        session.AddTurn("user", "t3");

        Assert.Equal(3, session.TurnCount);
        Assert.Equal(
            [("user", "t1"), ("assistant", "t2"), ("user", "t3")],
            session.Turns.Select(t => (t.Role, t.Content)).ToArray());
    }

    [Fact]
    public void TakeOldest_RemovesAndReturnsExactlyNOldest()
    {
        var session = new ConversationSession();
        for (var i = 1; i <= 5; i++)
            session.AddTurn("user", $"turn-{i}");

        var oldest = session.TakeOldest(2);

        Assert.Equal(
            ["turn-1", "turn-2"],
            oldest.Select(t => t.Content).ToArray());
        Assert.Equal(
            ["turn-3", "turn-4", "turn-5"],
            session.Turns.Select(t => t.Content).ToArray());
        Assert.Equal(3, session.TurnCount);
    }

    [Fact]
    public void TakeOldest_MoreThanAvailable_ReturnsAllTurns()
    {
        var session = new ConversationSession();
        session.AddTurn("user", "only");

        var oldest = session.TakeOldest(10);

        Assert.Equal(["only"], oldest.Select(t => t.Content).ToArray());
        Assert.Equal(0, session.TurnCount);
    }
}

public sealed class ConversationMemoryTests
{
    [Fact]
    public void Get_FirstAccess_CreatesNewSession()
    {
        var memory = new ConversationMemory();

        var session = memory.Get("session-a");

        Assert.NotNull(session);
        Assert.Equal(0, session.TurnCount);
        Assert.Equal("", session.Summary);
    }

    [Fact]
    public void Get_RepeatedAccess_ReturnsSameInstance()
    {
        var memory = new ConversationMemory();

        var first = memory.Get("session-a");
        first.AddTurn("user", "hello");
        var second = memory.Get("session-a");

        Assert.Same(first, second);
        Assert.Equal(1, second.TurnCount);
    }

    [Fact]
    public void Get_DifferentSessionIds_AreIsolated()
    {
        var memory = new ConversationMemory();

        var a = memory.Get("session-a");
        var b = memory.Get("session-b");
        a.AddTurn("user", "for-a");
        b.AddTurn("user", "for-b");

        Assert.NotSame(a, b);
        Assert.Equal(["for-a"], a.Turns.Select(t => t.Content).ToArray());
        Assert.Equal(["for-b"], b.Turns.Select(t => t.Content).ToArray());
    }
}

public sealed class LlmConversationCompactorTests
{
    static void AddTurns(ConversationSession session, int from, int to)
    {
        for (var i = from; i <= to; i++)
            session.AddTurn(i % 2 == 0 ? "assistant" : "user", $"turn-{i}");
    }

    [Fact]
    public async Task AtOrBelowThreshold_DoesNotCompact()
    {
        var chat = new CountingChatClient();
        var compactor = new LlmConversationCompactor(chat);
        var session = new ConversationSession();
        AddTurns(session, 1, 8);

        await compactor.CompactAsync(session);

        Assert.Equal(0, chat.CompleteCallCount);
        Assert.Equal("", session.Summary);
        Assert.Equal(8, session.TurnCount);
    }

    [Fact]
    public async Task NineTurns_FoldsOldestFourIntoSummary()
    {
        var chat = new CountingChatClient { Reply = "folded summary" };
        var compactor = new LlmConversationCompactor(chat);
        var session = new ConversationSession();
        AddTurns(session, 1, 9);

        await compactor.CompactAsync(session);

        Assert.Equal(1, chat.CompleteCallCount);
        Assert.Equal("folded summary", session.Summary);
        Assert.Equal(
            ["turn-5", "turn-6", "turn-7", "turn-8", "turn-9"],
            session.Turns.Select(t => t.Content).ToArray());
    }

    [Fact]
    public async Task Compaction_IdempotentSafe_SecondRunUnderThresholdDoesNothing()
    {
        var chat = new CountingChatClient { Reply = "first summary" };
        var compactor = new LlmConversationCompactor(chat);
        var session = new ConversationSession();
        AddTurns(session, 1, 9);

        await compactor.CompactAsync(session);
        await compactor.CompactAsync(session);

        Assert.Equal(1, chat.CompleteCallCount);
        Assert.Equal("first summary", session.Summary);
        Assert.Equal(5, session.TurnCount);
    }

    [Fact]
    public async Task CompactAfterMoreTurns_MergesWithPreviousSummary()
    {
        var chat = new CountingChatClient { Reply = "first summary" };
        var compactor = new LlmConversationCompactor(chat);
        var session = new ConversationSession();
        AddTurns(session, 1, 9);
        await compactor.CompactAsync(session);

        chat.Reply = "merged summary";
        AddTurns(session, 10, 13);
        await compactor.CompactAsync(session);

        Assert.Equal(2, chat.CompleteCallCount);
        Assert.Equal("merged summary", session.Summary);
        Assert.Equal(
            ["turn-9", "turn-10", "turn-11", "turn-12", "turn-13"],
            session.Turns.Select(t => t.Content).ToArray());

        // The previous summary must be carried into the merge request so it is not lost.
        var userMessage = chat.LastRequest.Single(m => m.Role == "user");
        Assert.Contains("first summary", userMessage.Content);
        Assert.Contains("turn-5", userMessage.Content);
        Assert.Contains("turn-8", userMessage.Content);
    }

    [Fact]
    public async Task LongReply_SummaryLimitedToMaxWords()
    {
        var longReply = string.Join(' ', Enumerable.Range(1, 200).Select(i => $"word{i}"));
        var chat = new CountingChatClient { Reply = longReply };
        var compactor = new LlmConversationCompactor(chat);
        var session = new ConversationSession();
        AddTurns(session, 1, 9);

        await compactor.CompactAsync(session);

        var words = session.Summary.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(
            words.Length <= 120,
            $"Expected summary of at most 120 words but got {words.Length}.");
    }

    [Fact]
    public async Task Compactor_SubmitsOldestFourTurnsForSummarization()
    {
        var chat = new CountingChatClient { Reply = "folded summary" };
        var compactor = new LlmConversationCompactor(chat);
        var session = new ConversationSession();
        AddTurns(session, 1, 9);

        await compactor.CompactAsync(session);

        var userMessage = chat.LastRequest.Single(m => m.Role == "user");
        Assert.Contains("user: turn-1", userMessage.Content);
        Assert.Contains("assistant: turn-2", userMessage.Content);
        Assert.Contains("user: turn-3", userMessage.Content);
        Assert.Contains("assistant: turn-4", userMessage.Content);
        // Newer turns stay in the session and are not part of the fold request.
        Assert.DoesNotContain("turn-9", userMessage.Content);
    }
}
