using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RagLab.Contracts;
using RagLab.Data;
using RagLab.Llm;
using RagLab.Memory;

namespace RagLab.IntegrationTests;

/// <summary>
/// T-07: session persistence across an application restart, against the shared pgvector
/// app. Chat turns are built through /api/chat; a "restart" is simulated by constructing
/// a brand-new DbConversationSessionStore over the same database (exactly what a fresh
/// process would do), proving turns and summary live in Postgres, not in memory.
/// </summary>
[Collection("Integration")]
public sealed class SessionPersistenceTests(RagLabApp app) : IAsyncLifetime
{
    const string SessionId = "t-07-persist";

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    DbConversationSessionStore FreshStore()
        => new(app.Services.GetRequiredService<IDbContextFactory<RagDbContext>>());

    static async Task<string> ChatAsync(HttpClient client, string sessionId, string message)
    {
        var response = await client.PostAsJsonAsync("/api/chat", new { sessionId, message });
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        if (body.Contains("\"type\":\"error\"")) throw new Exception("CHAT ERROR: " + body);
        return body;
    }

    [Fact]
    public async Task ChatTurns_SurviveRestart()
    {
        app.Chat.Inner = new FakeChatClient { Reply = "answer one " };
        await ChatAsync(app.Client, SessionId, "msg-1");
        await ChatAsync(app.Client, SessionId, "msg-2");

        // "Restart": a brand new store over the SAME database — no in-memory cache.
        var session = FreshStore().Get(SessionId);

        Assert.Equal(
            [("user", "msg-1"), ("assistant", "answer one "), ("user", "msg-2"), ("assistant", "answer one ")],
            session.Turns.Select(t => (t.Role, t.Content)).ToArray());
        Assert.Equal(4, CountMessages(SessionId));
    }

    [Fact]
    public async Task Sessions_AreIsolated_AcrossRestart()
    {
        app.Chat.Inner = new FakeChatClient { Reply = "reply " };
        await ChatAsync(app.Client, "t-07-iso-a", "for-a");
        await ChatAsync(app.Client, "t-07-iso-b", "for-b");

        var fresh = FreshStore();
        var a = fresh.Get("t-07-iso-a");
        var b = fresh.Get("t-07-iso-b");

        Assert.Equal(
            [("user", "for-a"), ("assistant", "reply ")],
            a.Turns.Select(t => (t.Role, t.Content)).ToArray());
        Assert.Equal(
            [("user", "for-b"), ("assistant", "reply ")],
            b.Turns.Select(t => (t.Role, t.Content)).ToArray());
    }

    [Fact]
    public async Task Compaction_SummaryAndRemainingTurns_SurviveRestart()
    {
        var chat = new ChatCallCountingClient { Reply = "compacted summary " };
        app.Chat.Inner = chat;
        for (var i = 1; i <= 5; i++)
            await ChatAsync(app.Client, "t-07-compaction", $"msg-{i}");

        // 5 requests x 2 turns = 10 turns; the 5th request crosses the 8-turn threshold
        // and folds the oldest 4 turns into an LLM-generated summary.
        Assert.Equal(1, chat.CompleteCallCount);

        var session = FreshStore().Get("t-07-compaction");

        Assert.Equal("compacted summary ", session.Summary);
        Assert.Equal(6, session.TurnCount);
        Assert.Equal("msg-3", session.Turns[0].Content);
        Assert.Equal("msg-5", session.Turns[^2].Content);
    }

    [Fact]
    public async Task Chat_HappyPath_StillStreamsAndPersistsTurns()
    {
        app.Chat.Inner = new FakeChatClient { Reply = "streamed answer " };
        var body = await ChatAsync(app.Client, "t-07-happy", "what is alpha?");

        Assert.Contains("\"type\":\"trace\"", body);
        Assert.Contains("\"type\":\"token\"", body);
        Assert.Contains("streamed ", body);
        Assert.Contains("\"type\":\"done\"", body);

        var session = FreshStore().Get("t-07-happy");
        Assert.Equal(
            [("user", "what is alpha?"), ("assistant", "streamed answer ")],
            session.Turns.Select(t => (t.Role, t.Content)).ToArray());
    }

    int CountMessages(string sessionId)
    {
        using var db = app.Services.GetRequiredService<IDbContextFactory<RagDbContext>>().CreateDbContext();
        var connection = db.Database.GetDbConnection();
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM chat_messages WHERE session_id = @value";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "value";
        parameter.Value = sessionId;
        command.Parameters.Add(parameter);
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>Counts non-streaming CompleteAsync calls (the base fake only counts streaming).</summary>
sealed class ChatCallCountingClient : IChatClient
{
    readonly FakeChatClient inner = new();

    public string Reply
    {
        get => inner.Reply;
        set => inner.Reply = value;
    }

    public int CompleteCallCount;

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
