using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pgvector.EntityFrameworkCore;
using RagLab.Configuration;

namespace RagLab.Data;

public sealed class RagDbContext(
    DbContextOptions<RagDbContext> options,
    IOptions<LlmOptions> llmOptions) : DbContext(options)
{
    public DbSet<DocumentEntity> Documents => Set<DocumentEntity>();
    public DbSet<ChunkEntity> Chunks => Set<ChunkEntity>();
    public DbSet<ChatSessionEntity> ChatSessions => Set<ChatSessionEntity>();
    public DbSet<ChatMessageEntity> ChatMessages => Set<ChatMessageEntity>();


    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var dimensions = llmOptions.Value.EmbeddingDimensions;

        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<DocumentEntity>(entity =>
        {
            entity.ToTable("documents", table =>
                table.HasCheckConstraint("documents_supported_extension", "name ~* '\\.(txt|md)$'"));
            entity.HasKey(document => document.Id);
            entity.Property(document => document.Id).HasColumnName("id");
            entity.Property(document => document.Name).HasColumnName("name").IsRequired();
            entity.Property(document => document.UploadedAt).HasColumnName("uploaded_at").HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<ChunkEntity>(entity =>
        {
            entity.ToTable("chunks");
            entity.HasKey(chunk => chunk.Id);
            entity.Property(chunk => chunk.Id).HasColumnName("id");
            entity.Property(chunk => chunk.DocumentId).HasColumnName("document_id").IsRequired();
            entity.Property(chunk => chunk.ChunkIndex).HasColumnName("chunk_index").IsRequired();
            entity.Property(chunk => chunk.Text).HasColumnName("text").IsRequired();
            entity.Property(chunk => chunk.Embedding).HasColumnName("embedding").HasColumnType($"vector({dimensions})").IsRequired();

            entity.HasIndex(chunk => new { chunk.DocumentId, chunk.ChunkIndex }).IsUnique();
            entity.HasOne(chunk => chunk.Document)
                .WithMany(document => document.Chunks)
                .HasForeignKey(chunk => chunk.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

        // pgvector's HNSW index supports at most 2,000 dimensions for the vector type.
        if (dimensions <= 2000)
            entity.HasIndex(chunk => chunk.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
        });

        modelBuilder.Entity<ChatSessionEntity>(entity =>
        {
            entity.ToTable("chat_sessions");
            entity.HasKey(session => session.Id);
            entity.Property(session => session.Id).HasColumnName("id");
            entity.Property(session => session.Summary).HasColumnName("summary").IsRequired().HasDefaultValue("");
            entity.Property(session => session.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<ChatMessageEntity>(entity =>
        {
            entity.ToTable("chat_messages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(message => message.SessionId).HasColumnName("session_id").IsRequired();
            entity.Property(message => message.Role).HasColumnName("role").IsRequired();
            entity.Property(message => message.Content).HasColumnName("content").IsRequired();
            entity.Property(message => message.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");

            entity.HasIndex(message => new { message.SessionId, message.Id });
            entity.HasOne(message => message.Session)
                .WithMany(session => session.Messages)
                .HasForeignKey(message => message.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
