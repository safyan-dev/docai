using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pgvector.EntityFrameworkCore;
using DocAI.Configuration;
using DocAI.Documents;
using DocAI.Orchestration;

namespace DocAI.Data;

public sealed class RagDbContext(
    DbContextOptions<RagDbContext> options,
    IOptions<LlmOptions> llmOptions) : DbContext(options)
{
    public DbSet<DocumentEntity> Documents => Set<DocumentEntity>();
    public DbSet<ChunkEntity> Chunks => Set<ChunkEntity>();
    public DbSet<ChatSessionEntity> ChatSessions => Set<ChatSessionEntity>();
    public DbSet<ChatMessageEntity> ChatMessages => Set<ChatMessageEntity>();
    public DbSet<DeliverableEntity> Deliverables => Set<DeliverableEntity>();


    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var dimensions = llmOptions.Value.EmbeddingDimensions;

        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<DocumentEntity>(entity =>
        {
            entity.ToTable("documents");
            entity.HasKey(document => document.Id);
            entity.Property(document => document.Id).HasColumnName("id");
            entity.Property(document => document.SessionId).HasColumnName("session_id").IsRequired();
            entity.Property(document => document.Name).HasColumnName("name").IsRequired();
            entity.Property(document => document.Status).HasColumnName("status").HasConversion<string>().IsRequired();
            entity.Property(document => document.ErrorMessage).HasColumnName("error_message");
            entity.Property(document => document.StatusUpdatedAt).HasColumnName("status_updated_at").HasDefaultValueSql("now()");
            entity.Property(document => document.UploadedAt).HasColumnName("uploaded_at").HasDefaultValueSql("now()");

            entity.HasIndex(document => new { document.SessionId, document.Status });
            entity.HasOne(document => document.Session)
                .WithMany(session => session.Documents)
                .HasForeignKey(document => document.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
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
            entity.Property(session => session.Title).HasColumnName("title").IsRequired().HasDefaultValue("");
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

        modelBuilder.Entity<DeliverableEntity>(entity =>
        {
            entity.ToTable("deliverables");
            entity.HasKey(deliverable => deliverable.Id);
            entity.Property(deliverable => deliverable.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(deliverable => deliverable.ReportId).HasColumnName("report_id");
            entity.Property(deliverable => deliverable.SessionId).HasColumnName("session_id");
            entity.Property(deliverable => deliverable.MessageId).HasColumnName("message_id");
            entity.Property(deliverable => deliverable.Title).HasColumnName("title").IsRequired();
            entity.Property(deliverable => deliverable.Format).HasColumnName("format").IsRequired();
            entity.Property(deliverable => deliverable.ContentMd).HasColumnName("content_md").IsRequired();
            entity.Property(deliverable => deliverable.ReferencesJson).HasColumnName("references_json").HasColumnType("jsonb").IsRequired();
            entity.Property(deliverable => deliverable.CreatedAt).HasColumnName("created_at");

            entity.HasIndex(deliverable => deliverable.ReportId).IsUnique()
                .HasFilter("report_id IS NOT NULL");
            entity.HasIndex(deliverable => new { deliverable.SessionId, deliverable.MessageId, deliverable.CreatedAt });
        });
    }
}
