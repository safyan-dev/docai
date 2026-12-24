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
    public DbSet<PlanEntity> Plans => Set<PlanEntity>();
    public DbSet<RunEntity> Runs => Set<RunEntity>();
    public DbSet<AgentExecutionEntity> AgentExecutions => Set<AgentExecutionEntity>();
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

        modelBuilder.Entity<PlanEntity>(entity =>
        {
            entity.ToTable("plans");
            entity.HasKey(plan => plan.Id);
            entity.Property(plan => plan.Id).HasColumnName("id");
            entity.Property(plan => plan.PlanJson).HasColumnName("plan_json").HasColumnType("jsonb").IsRequired();
            entity.Property(plan => plan.Status).HasColumnName("status").HasConversion<string>().IsRequired();
            entity.Property(plan => plan.CreatedAt).HasColumnName("created_at");
            entity.Property(plan => plan.ApprovedBy).HasColumnName("approved_by");
            entity.Property(plan => plan.ApprovedAt).HasColumnName("approved_at");
        });

        modelBuilder.Entity<RunEntity>(entity =>
        {
            entity.ToTable("runs");
            entity.HasKey(run => run.Id);
            entity.Property(run => run.Id).HasColumnName("id");
            entity.Property(run => run.PlanId).HasColumnName("plan_id").IsRequired();
            entity.Property(run => run.Status).HasColumnName("status").HasConversion<string>().IsRequired();
            entity.Property(run => run.Error).HasColumnName("error");
            entity.Property(run => run.StartedAt).HasColumnName("started_at");
            entity.Property(run => run.FinishedAt).HasColumnName("finished_at");
            entity.Property(run => run.PromptTokens).HasColumnName("prompt_tokens");
            entity.Property(run => run.CompletionTokens).HasColumnName("completion_tokens");
            entity.Property(run => run.CreatedAt).HasColumnName("created_at");

            entity.HasIndex(run => run.PlanId);
            entity.HasIndex(run => run.Status);
            entity.HasOne(run => run.Plan)
                .WithMany(plan => plan.Runs)
                .HasForeignKey(run => run.PlanId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentExecutionEntity>(entity =>
        {
            entity.ToTable("agent_executions");
            entity.HasKey(execution => execution.Id);
            entity.Property(execution => execution.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(execution => execution.RunId).HasColumnName("run_id").IsRequired();
            entity.Property(execution => execution.StepId).HasColumnName("step_id").IsRequired();
            entity.Property(execution => execution.Agent).HasColumnName("agent").HasConversion<string>().IsRequired();
            entity.Property(execution => execution.Instruction).HasColumnName("instruction").IsRequired();
            entity.Property(execution => execution.Status).HasColumnName("status").HasConversion<string>().IsRequired();
            entity.Property(execution => execution.Attempt).HasColumnName("attempt");
            entity.Property(execution => execution.Output).HasColumnName("output");
            entity.Property(execution => execution.StartedAt).HasColumnName("started_at");
            entity.Property(execution => execution.FinishedAt).HasColumnName("finished_at");
            entity.Property(execution => execution.PromptTokens).HasColumnName("prompt_tokens");
            entity.Property(execution => execution.CompletionTokens).HasColumnName("completion_tokens");

            entity.HasIndex(execution => execution.RunId);
            entity.HasOne(execution => execution.Run)
                .WithMany(run => run.Executions)
                .HasForeignKey(execution => execution.RunId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DeliverableEntity>(entity =>
        {
            entity.ToTable("deliverables");
            entity.HasKey(deliverable => deliverable.Id);
            entity.Property(deliverable => deliverable.Id).HasColumnName("id").ValueGeneratedOnAdd();
            entity.Property(deliverable => deliverable.RunId).HasColumnName("run_id");
            entity.Property(deliverable => deliverable.ReportId).HasColumnName("report_id");
            entity.Property(deliverable => deliverable.SessionId).HasColumnName("session_id");
            entity.Property(deliverable => deliverable.MessageId).HasColumnName("message_id");
            entity.Property(deliverable => deliverable.Title).HasColumnName("title").IsRequired();
            entity.Property(deliverable => deliverable.Format).HasColumnName("format").IsRequired();
            entity.Property(deliverable => deliverable.ContentMd).HasColumnName("content_md").IsRequired();
            entity.Property(deliverable => deliverable.ReferencesJson).HasColumnName("references_json").HasColumnType("jsonb").IsRequired();
            entity.Property(deliverable => deliverable.CreatedAt).HasColumnName("created_at");

            entity.HasIndex(deliverable => deliverable.RunId).IsUnique()
                .HasFilter("run_id IS NOT NULL");
            entity.HasIndex(deliverable => deliverable.ReportId).IsUnique()
                .HasFilter("report_id IS NOT NULL");
            entity.HasIndex(deliverable => new { deliverable.SessionId, deliverable.MessageId, deliverable.CreatedAt });
        });
    }
}
