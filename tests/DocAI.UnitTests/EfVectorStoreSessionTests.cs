using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pgvector.EntityFrameworkCore;
using DocAI.Configuration;
using DocAI.Data;
using DocAI.Documents;
using DocAI.Search;
using Testcontainers.PostgreSql;

namespace DocAI.UnitTests;

public sealed class EfVectorStoreSessionFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; private set; } = null!;

    DbContextOptions<RagDbContext> options = null!;

    public async Task InitializeAsync()
    {
        Container = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();
        await Container.StartAsync();

        options = new DbContextOptionsBuilder<RagDbContext>()
            .UseNpgsql(Container.GetConnectionString(), npgsql => npgsql.UseVector())
            .Options;

        await using var db = CreateContext();
        await db.Database.ExecuteSqlRawAsync("CREATE EXTENSION IF NOT EXISTS vector");
        MigrationEmbeddingDimensions.Current = new LlmOptions().EmbeddingDimensions;
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();

    public RagDbContext CreateContext() =>
        new(options, Options.Create(new LlmOptions { EmbeddingDimensions = 768 }));

    public EfVectorStore CreateStore() => new(new EfVectorStoreDbFactory(options));

    sealed class EfVectorStoreDbFactory(DbContextOptions<RagDbContext> options) : IDbContextFactory<RagDbContext>
    {
        public RagDbContext CreateDbContext() =>
            new(options, Options.Create(new LlmOptions { EmbeddingDimensions = 768 }));
    }
}

[CollectionDefinition(nameof(EfVectorStoreSessionCollection))]
public sealed class EfVectorStoreSessionCollection : ICollectionFixture<EfVectorStoreSessionFixture>;

[Collection(nameof(EfVectorStoreSessionCollection))]
public sealed class EfVectorStoreSessionTests(EfVectorStoreSessionFixture fixture)
{
    [Fact]
    public void Add_persists_session_id_and_ready_status()
    {
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        var store = fixture.CreateStore();
        store.Add([new Chunk("doc1", "notes.txt", 0, "alpha text", vector)]);

        using var db = fixture.CreateContext();
        var document = db.Documents.AsNoTracking().Single();
        Assert.Equal(DocumentSessionKeys.UnscopedUpload, document.SessionId);
        Assert.Equal(IngestStatus.Ready, document.Status);
        Assert.Null(document.ErrorMessage);
        Assert.True(db.ChatSessions.Any(session => session.Id == DocumentSessionKeys.UnscopedUpload));
    }
}