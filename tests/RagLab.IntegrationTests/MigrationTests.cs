using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using RagLab.Configuration;
using RagLab.Data;

namespace RagLab.IntegrationTests;

/// <summary>
/// Verifies that EF migrations reproduce the full schema on a fresh, empty database.
/// Runs against a dedicated <c>migration_test</c> database on the shared pgvector server —
/// NOT the app host's database, which the shared WebApplicationFactory migrates at startup.
/// </summary>
[Collection("Integration")]
public sealed class MigrationTests(RagLabApp app) : IAsyncLifetime
{
    const string MigrationDatabase = "migration_test";

    RagDbContext db = null!;
    NpgsqlConnection data = null!;
    int? previousDimensions;

    public async Task InitializeAsync()
    {
        // Recreate a clean database outside the app host's control.
        var admin = new NpgsqlConnectionStringBuilder(app.PostgresConnectionString) { Database = "postgres", Pooling = false };
        await using (var adminConnection = new NpgsqlConnection(admin.ConnectionString))
        {
            await adminConnection.OpenAsync();
            await using var command = adminConnection.CreateCommand();
            command.CommandText = $"DROP DATABASE IF EXISTS {MigrationDatabase} WITH (FORCE); CREATE DATABASE {MigrationDatabase};";
            await command.ExecuteNonQueryAsync();
        }

        var target = new NpgsqlConnectionStringBuilder(app.PostgresConnectionString) { Database = MigrationDatabase, Pooling = false };
        data = new NpgsqlConnection(target.ConnectionString);
        await data.OpenAsync();

        var options = new DbContextOptionsBuilder<RagDbContext>()
            .UseNpgsql(target.ConnectionString, npgsql => npgsql.UseVector())
            .Options;
        db = new RagDbContext(options, Options.Create(new LlmOptions()));

        // Mirror a production deployment: the host publishes the configured
        // embedding dimension (the LlmOptions default is 768) before migrating.
        previousDimensions = MigrationEmbeddingDimensions.Current;
        MigrationEmbeddingDimensions.Current = new LlmOptions().EmbeddingDimensions;
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        MigrationEmbeddingDimensions.Current = previousDimensions;
        await data.DisposeAsync();
        await db.DisposeAsync();
    }

    async Task<List<string>> Query(string sql)
    {
        var results = new List<string>();
        await using var command = data.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            results.Add(reader.GetString(0));
        return results;
    }

    [Fact]
    public async Task Migrate_creates_all_tables()
    {
        var tables = await Query("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'");
        Assert.Contains("documents", tables);
        Assert.Contains("chunks", tables);
        Assert.Contains("chat_sessions", tables);
        Assert.Contains("chat_messages", tables);
        Assert.Contains("plans", tables);
        Assert.Contains("runs", tables);
        Assert.Contains("agent_executions", tables);
        Assert.Contains("deliverables", tables);
    }

    [Fact]
    public async Task Migrate_enables_the_vector_extension()
    {
        var extensions = await Query("SELECT extname FROM pg_extension");
        Assert.Contains("vector", extensions);
    }

    [Fact]
    public async Task Chunks_embedding_column_is_vector_768()
    {
        var type = await Query(
            "SELECT format_type(atttypid, atttypmod) FROM pg_attribute " +
            "WHERE attrelid = 'chunks'::regclass AND attname = 'embedding' AND NOT attisdropped");
        Assert.Equal(["vector(768)"], type);
    }

    [Fact]
    public async Task Documents_has_the_name_format_check_constraint()
    {
        var constraints = await Query(
            "SELECT conname FROM pg_constraint WHERE conrelid = 'documents'::regclass AND contype = 'c'");
        Assert.Contains("documents_supported_extension", constraints);
    }

    [Fact]
    public async Task Chunks_embedding_has_an_hnsw_cosine_index()
    {
        var methods = await Query(
            "SELECT am.amname FROM pg_index i " +
            "JOIN pg_class c ON c.oid = i.indexrelid " +
            "JOIN pg_am am ON am.oid = c.relam " +
            "WHERE i.indrelid = 'chunks'::regclass");
        Assert.Contains("hnsw", methods);
    }

    [Fact]
    public async Task Chunks_hnsw_index_uses_the_cosine_operator_class()
    {
        var opclasses = await Query(
            "SELECT opc.opcname FROM pg_index i " +
            "JOIN pg_class c ON c.oid = i.indexrelid " +
            "JOIN pg_am am ON am.oid = c.relam " +
            "JOIN pg_opclass opc ON opc.oid = ANY (i.indclass) " +
            "WHERE i.indrelid = 'chunks'::regclass AND am.amname = 'hnsw'");
        Assert.Contains("vector_cosine_ops", opclasses);
    }

    [Fact]
    public async Task Migrating_again_is_a_no_op()
    {
        var before = await Query("SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"");
        await db.Database.MigrateAsync();
        var after = await Query("SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"");
        Assert.Equal(before, after);
    }
}
