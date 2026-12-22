using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pgvector.EntityFrameworkCore;
using RagLab.Configuration;
using RagLab.Contracts;
using RagLab.Data;
using RagLab.Llm;
using RagLab.Memory;
using Testcontainers.PostgreSql;
using Xunit;

namespace RagLab.IntegrationTests;

/// <summary>
/// T-07: session persistence across an application restart. A WebApplicationFactory is
/// pointed at a real Postgres (pgvector) container with faked LLM clients; chat turns are
/// built through /api/chat, the factory is disposed (simulating a restart), and a NEW
/// factory against the SAME database must reconstruct the session's turns and summary.
/// </summary>
public sealed class PostgresChatFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Container = new PostgreSqlBuilder("pgvector/pgvector:pg17")
            .Build();
        await Container.StartAsync();
    }

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();

    public RagDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<RagDbContext>()
            .UseNpgsql(Container.GetConnectionString(), npgsql => npgsql.UseVector())
            .Options;
        return new RagDbContext(options, Microsoft.Extensions.Options.Options.Create(new LlmOptions { EmbeddingDimensions = 768 }));
    }

    public int CountMessages(string sessionId)
    {
        using var db = CreateContext();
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

public sealed class SessionPersistenceTests(PostgresChatFixture fixture) : IClassFixture<PostgresChatFixture>
{
    const string SessionId = "t-07-persist";

    WebApplicationFactory<Program> CreateFactory(IChatClient chat)
    {
        var embeddings = new FakeEmbeddingClient { DefaultVector = new float[768] };
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", fixture.Container.GetConnectionString());
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IChatClient>(chat);
                services.AddSingleton<IEmbeddingClient>(embeddings);
            });
        });
    }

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
        var chat = new FakeChatClient { Reply = "answer one " };
        var factory1 = CreateFactory(chat);
        try
        {
            var client = factory1.CreateClient();
            await ChatAsync(client, SessionId, "msg-1");
            await ChatAsync(client, SessionId, "msg-2");
        }
        finally
        {
            await factory1.DisposeAsync();
        }

        // "Restart": a brand new factory over the SAME database, first factory disposed.
        await using var factory2 = CreateFactory(new FakeChatClient());
        var store = factory2.Services.GetRequiredService<ISessionStore>();
        var session = store.Get(SessionId);

        Assert.Equal(
            [("user", "msg-1"), ("assistant", "answer one "), ("user", "msg-2"), ("assistant", "answer one ")],
            session.Turns.Select(t => (t.Role, t.Content)).ToArray());

        Assert.Equal(4, fixture.CountMessages(SessionId));
    }

    [Fact]
    public async Task Sessions_AreIsolated_AcrossRestart()
    {
        var factory1 = CreateFactory(new FakeChatClient { Reply = "reply " });
        try
        {
            var client = factory1.CreateClient();
            await ChatAsync(client, "t-07-iso-a", "for-a");
            await ChatAsync(client, "t-07-iso-b", "for-b");
        }
        finally
        {
            await factory1.DisposeAsync();
        }

        await using var factory2 = CreateFactory(new FakeChatClient());
        var store = factory2.Services.GetRequiredService<ISessionStore>();

        var a = store.Get("t-07-iso-a");
        var b = store.Get("t-07-iso-b");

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
        var factory1 = CreateFactory(chat);
        try
        {
            var client = factory1.CreateClient();
            for (var i = 1; i <= 5; i++)
                await ChatAsync(client, "t-07-compaction", $"msg-{i}");
        }
        finally
        {
            await factory1.DisposeAsync();
        }

        // 5 requests x 2 turns = 10 turns; the 5th request crosses the 8-turn threshold
        // and folds the oldest 4 turns into an LLM-generated summary.
        Assert.Equal(1, chat.CompleteCallCount);

        await using var factory2 = CreateFactory(new FakeChatClient());
        var store = factory2.Services.GetRequiredService<ISessionStore>();
        var session = store.Get("t-07-compaction");

        Assert.Equal("compacted summary ", session.Summary);
        Assert.Equal(6, session.TurnCount);
        Assert.Equal("msg-3", session.Turns[0].Content);
        Assert.Equal("msg-5", session.Turns[^2].Content);
    }

    [Fact]
    public async Task Chat_HappyPath_StillStreamsAndPersistsTurns()
    {
        var factory = CreateFactory(new FakeChatClient { Reply = "streamed answer " });
        try
        {
            var client = factory.CreateClient();
            var body = await ChatAsync(client, "t-07-happy", "what is alpha?");

            Assert.Contains("\"type\":\"trace\"", body);
            Assert.Contains("\"type\":\"token\"", body);
            Assert.Contains("streamed ", body);
            Assert.Contains("\"type\":\"done\"", body);

            var store = factory.Services.GetRequiredService<ISessionStore>();
            var session = store.Get("t-07-happy");
            Assert.Equal(
                [("user", "what is alpha?"), ("assistant", "streamed answer ")],
                session.Turns.Select(t => (t.Role, t.Content)).ToArray());
        }
        finally
        {
            await factory.DisposeAsync();
        }
    }
}
