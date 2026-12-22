using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pgvector.EntityFrameworkCore;
using RagLab.Configuration;
using RagLab.Data;
using RagLab.Memory;
using Testcontainers.PostgreSql;
using Xunit;

namespace RagLab.UnitTests;

/// <summary>
/// T-07: DB-backed session store contract suite. Drives DbConversationSessionStore
/// directly (no HTTP) against a real Postgres (pgvector) container so the schema and
/// persistence semantics are exercised exactly as in production. Row-level assertions
/// read chat_messages/chat_sessions through raw SQL to stay decoupled from the EF model.
/// </summary>
public sealed class PostgresSessionFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; private set; } = null!;

    DbContextOptions<RagDbContext> Options { get; set; } = null!;

    public async Task InitializeAsync()
    {
        Container = new PostgreSqlBuilder("pgvector/pgvector:pg17")
            .Build();
        await Container.StartAsync();

        Options = new DbContextOptionsBuilder<RagDbContext>()
            .UseNpgsql(Container.GetConnectionString(), npgsql => npgsql.UseVector())
            .Options;

        await using var db = CreateContext();
        await db.Database.ExecuteSqlRawAsync("CREATE EXTENSION IF NOT EXISTS vector");
        await db.Database.EnsureCreatedAsync();
    }

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();

    public RagDbContext CreateContext() =>
        new(Options, Microsoft.Extensions.Options.Options.Create(new LlmOptions { EmbeddingDimensions = 768 }));

    public DbConversationSessionStore CreateStore() => new(new TestDbContextFactory(Options));

    public int CountRows(string table, string whereColumn, string whereValue)
    {
        using var db = CreateContext();
        var connection = db.Database.GetDbConnection();
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE {whereColumn} = @value";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "value";
        parameter.Value = whereValue;
        command.Parameters.Add(parameter);
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public List<(string Role, string Content)> ReadMessages(string sessionId)
    {
        using var db = CreateContext();
        var connection = db.Database.GetDbConnection();
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT role, content FROM chat_messages WHERE session_id = @value ORDER BY id";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "value";
        parameter.Value = sessionId;
        command.Parameters.Add(parameter);
        using var reader = command.ExecuteReader();
        var rows = new List<(string, string)>();
        while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1)));
        return rows;
    }

    public string? ReadSummary(string sessionId)
    {
        using var db = CreateContext();
        var connection = db.Database.GetDbConnection();
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT summary FROM chat_sessions WHERE id = @value";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "value";
        parameter.Value = sessionId;
        command.Parameters.Add(parameter);
        var result = command.ExecuteScalar();
        return result is DBNull or null ? null : (string)result;
    }
}

sealed class TestDbContextFactory(DbContextOptions<RagDbContext> options) : IDbContextFactory<RagDbContext>
{
    public RagDbContext CreateDbContext() =>
        new(options, Microsoft.Extensions.Options.Options.Create(new LlmOptions { EmbeddingDimensions = 768 }));

    public Task<RagDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());
}

[CollectionDefinition("DbSessionStoreCollection")]
public sealed class DbSessionStoreCollection : ICollectionFixture<PostgresSessionFixture>
{
}

[Collection("DbSessionStoreCollection")]
public sealed class DbSessionStoreTests(PostgresSessionFixture fixture)
{
    [Fact]
    public void Get_FirstAccess_CreatesSessionRowAndReturnsSameLogicalSession()
    {
        var store = fixture.CreateStore();

        var first = store.Get("t-07-get");
        var second = store.Get("t-07-get");

        Assert.Same(first, second);
        Assert.Equal(0, first.TurnCount);
        Assert.Equal("", first.Summary);
        Assert.Equal(1, fixture.CountRows("chat_sessions", "id", "t-07-get"));
        Assert.Equal("", fixture.ReadSummary("t-07-get"));
    }

    [Fact]
    public void AddTurn_PersistsRowsAndReconstructsSameTurnsFromNewStoreInstance()
    {
        var store = fixture.CreateStore();
        var session = store.Get("t-07-turns");
        session.AddTurn("user", "hello");
        session.AddTurn("assistant", "hi there");

        var reloaded = fixture.CreateStore().Get("t-07-turns");

        Assert.Equal(
            [("user", "hello"), ("assistant", "hi there")],
            reloaded.Turns.Select(t => (t.Role, t.Content)).ToArray());
        Assert.Equal(
            [("user", "hello"), ("assistant", "hi there")],
            fixture.ReadMessages("t-07-turns"));
    }

    [Fact]
    public void DifferentSessionIds_AreIsolatedInDb()
    {
        var store = fixture.CreateStore();
        var a = store.Get("t-07-iso-a");
        var b = store.Get("t-07-iso-b");
        a.AddTurn("user", "for-a");
        b.AddTurn("user", "for-b");

        var reloadedA = fixture.CreateStore().Get("t-07-iso-a");
        var reloadedB = fixture.CreateStore().Get("t-07-iso-b");

        Assert.Equal(["for-a"], reloadedA.Turns.Select(t => t.Content).ToArray());
        Assert.Equal(["for-b"], reloadedB.Turns.Select(t => t.Content).ToArray());
        Assert.All(fixture.ReadMessages("t-07-iso-a"), row => Assert.Equal("for-a", row.Content));
        Assert.All(fixture.ReadMessages("t-07-iso-b"), row => Assert.Equal("for-b", row.Content));
    }

    [Fact]
    public void CompactionStyleMutation_RemainingTurnsAndSummary_PersistAcrossStoreInstances()
    {
        var store = fixture.CreateStore();
        var session = store.Get("t-07-compaction");
        for (var i = 1; i <= 9; i++)
            session.AddTurn(i % 2 == 0 ? "assistant" : "user", $"turn-{i}");

        session.TakeOldest(4);
        session.Summary = "folded summary";

        var reloaded = fixture.CreateStore().Get("t-07-compaction");

        Assert.Equal("folded summary", reloaded.Summary);
        Assert.Equal(
            ["turn-5", "turn-6", "turn-7", "turn-8", "turn-9"],
            reloaded.Turns.Select(t => t.Content).ToArray());
        Assert.Equal("folded summary", fixture.ReadSummary("t-07-compaction"));
        Assert.Equal(5, fixture.ReadMessages("t-07-compaction").Count);
        Assert.Equal("turn-5", fixture.ReadMessages("t-07-compaction")[0].Content);
    }

    [Fact]
    public void TwoStoreInstances_UsedSequentially_DoNotCorruptRows()
    {
        var store1 = fixture.CreateStore();
        var session1 = store1.Get("t-07-double-open");
        session1.AddTurn("user", "first from store-1");

        var store2 = fixture.CreateStore();
        var session2 = store2.Get("t-07-double-open");
        Assert.Equal(["first from store-1"], session2.Turns.Select(t => t.Content).ToArray());
        session2.AddTurn("user", "then from store-2");

        var reloaded = fixture.CreateStore().Get("t-07-double-open");

        Assert.Equal(
            ["first from store-1", "then from store-2"],
            reloaded.Turns.Select(t => t.Content).ToArray());
        Assert.Equal(2, fixture.ReadMessages("t-07-double-open").Count);
    }
}
