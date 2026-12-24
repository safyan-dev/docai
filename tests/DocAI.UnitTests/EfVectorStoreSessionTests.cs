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
    public void GetDocuments_without_session_filter_returns_all_sessions()
    {
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        var store = fixture.CreateStore();
        var before = store.GetDocuments().Count;
        store.Add("all-a", [new Chunk("all-a-1", "a.txt", 0, "a", vector)]);
        store.Add("all-b", [new Chunk("all-b-1", "b.txt", 0, "b", vector)]);

        Assert.Equal(before + 2, store.GetDocuments().Count);
    }

    [Fact]
    public void Add_rejects_blank_session_id()
    {
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        Assert.Throws<ArgumentException>(() =>
            fixture.CreateStore().Add("  ", [new Chunk("bad", "bad.txt", 0, "x", vector)]));
    }

    [Fact]
    public void Add_second_document_in_same_session_reuses_session_row()
    {
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        var store = fixture.CreateStore();
        using (var db = fixture.CreateContext())
        {
            store.Add("reuse-session", [new Chunk("reuse-1", "one.txt", 0, "one", vector)]);
            var sessionsAfterFirst = db.ChatSessions.Count(session => session.Id == "reuse-session");
            Assert.Equal(1, sessionsAfterFirst);

            store.Add("reuse-session", [new Chunk("reuse-2", "two.txt", 0, "two", vector)]);

            Assert.Equal(1, db.ChatSessions.Count(session => session.Id == "reuse-session"));
            Assert.Equal(2, store.GetDocuments("reuse-session").Count);
        }
    }

    [Fact]
    public void Remove_existing_document_deletes_chunks()
    {
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        var store = fixture.CreateStore();
        var id = store.Add("remove-session", [new Chunk("remove-1", "gone.txt", 0, "bye", vector)]);
        store.Remove(id);
        Assert.Null(store.GetChunks(id));
    }

    [Fact]
    public void GetChunks_returns_chunk_text_for_existing_document()
    {
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        var store = fixture.CreateStore();
        var id = store.Add("chunk-session", [new Chunk("chunk-1", "read.txt", 0, "payload", vector)]);
        var chunks = store.GetChunks(id);
        Assert.NotNull(chunks);
        Assert.Equal("payload", Assert.Single(chunks.Chunks).Text);
    }

    [Fact]
    public void GetChunks_missing_document_returns_null()
    {
        Assert.Null(fixture.CreateStore().GetChunks("missing-document"));
    }

    [Fact]
    public void Remove_missing_document_is_safe()
    {
        fixture.CreateStore().Remove("missing-document");
    }

    [Fact]
    public void Search_honors_document_id_scope()
    {
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        var store = fixture.CreateStore();
        store.Add("scope-a", [new Chunk("scope-a-1", "a.txt", 0, "aaa", vector)]);
        store.Add("scope-b", [new Chunk("scope-b-1", "b.txt", 0, "bbb", vector)]);

        var hits = store.Search(vector, k: 4, documentIds: ["scope-a-1"]);

        Assert.NotEmpty(hits);
        Assert.All(hits, hit => Assert.Equal("scope-a-1", hit.Chunk.DocId));
    }

    [Fact]
    public void Add_persists_session_id_and_ready_status()
    {
        var vector = Enumerable.Repeat(0.1f, 768).ToArray();
        var store = fixture.CreateStore();
        const string docId = "ef-session-status-doc";
        store.Add(DocumentSessionKeys.UnscopedUpload, [new Chunk(docId, "notes.txt", 0, "alpha text", vector)]);

        using var db = fixture.CreateContext();
        var document = db.Documents.AsNoTracking().Single(existing => existing.Id == docId);
        Assert.Equal(DocumentSessionKeys.UnscopedUpload, document.SessionId);
        Assert.Equal(IngestStatus.Ready, document.Status);
        Assert.Null(document.ErrorMessage);
        Assert.True(db.ChatSessions.Any(session => session.Id == DocumentSessionKeys.UnscopedUpload));
    }
}