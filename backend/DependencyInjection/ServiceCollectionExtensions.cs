using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pgvector.EntityFrameworkCore;
using DocAI.Configuration;
using DocAI.Data;
using DocAI.Documents;
using DocAI.Guardrails;
using DocAI.Llm;
using DocAI.Memory;
using DocAI.Monitoring;
using DocAI.Orchestration;
using DocAI.Rag;
using DocAI.Search;
using DocAI.Tools;

namespace DocAI.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddDocAI(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LlmOptions>(configuration.GetSection(LlmOptions.SectionName));
        services.Configure<CostEstimateOptions>(configuration.GetSection(CostEstimateOptions.SectionName));

        var postgresConnection = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Connection string 'Postgres' is not configured.");

        services.AddDbContextFactory<RagDbContext>(options =>
            options.UseNpgsql(postgresConnection, npgsql => npgsql.UseVector())
                // The vector column size follows Llm:EmbeddingDimensions at runtime, so the
                // model legitimately differs from the migrations snapshot whenever the
                // configured value is not the snapshot's 768 default.
                .ConfigureWarnings(warnings =>
                    warnings.Ignore(RelationalEventId.PendingModelChangesWarning)));
        services.AddHostedService<DatabaseInitializer>();

        services.AddHttpClient<IChatClient, OpenAiCompatibleChatClient>();
        services.AddHttpClient<IEmbeddingClient, OpenAiCompatibleEmbeddingClient>();

        services.AddSingleton<InjectionScanner>();
        services.AddSingleton<ITextChunker, TokenChunker>();
        services.AddSingleton<IVectorStore, EfVectorStore>();
        services.AddSingleton<ISessionDocumentIngestStore>(sp =>
            (ISessionDocumentIngestStore)sp.GetRequiredService<IVectorStore>());
        services.AddSingleton<IIngestWorker, DocumentIngestWorker>();
        services.AddSingleton<IngestOrchestrator>();
        services.AddSingleton<IDocumentIngestionService, DocumentIngestionService>();
        services.AddSingleton<IDocumentRepository>(sp => sp.GetRequiredService<IVectorStore>());
        services.AddSingleton<IVectorSearch>(sp => sp.GetRequiredService<IVectorStore>());
        services.AddSingleton<ISessionStore, DbConversationSessionStore>();
        services.AddSingleton<IChatSessionRepository, DbChatSessionRepository>();
        services.AddSingleton<IPromptBuilder>(new GuardedPromptBuilder(new RagPromptBuilder()));

        services.AddTransient<IConversationCompactor, LlmConversationCompactor>();
        services.AddSingleton<IIntentClassifier, RulesIntentClassifier>();
        services.AddSingleton<IReportWorkerStage, ReportDocumentWorker>();
        services.AddSingleton<IReportVerifierStage, ReportVerifierStage>();
        services.AddSingleton<IReportWriterStage, ReportWriterStage>();
        services.AddTransient<IReportPipeline, ReportPipeline>();
        services.AddTransient<IRetriever, DocumentRetriever>();
        services.AddTransient<IRagPipeline, RagPipeline>();

        // T-15: read-only tool catalog. Every ITool registered in DI is auto-registered
        // into the singleton IToolRegistry.
        services.AddSingleton<ITool, SearchDocsTool>();
        services.AddSingleton<ITool, ReadDocChunkTool>();
        services.AddSingleton<ITool, SummarizeTool>();
        services.AddSingleton<IToolRegistry>(sp => new ToolRegistry(
            sp.GetServices<ITool>(),
            sp.GetService<ILogger<ToolRegistry>>()));
        services.AddSingleton<EventHub>();

        // T-11: NL-task planner. The plan store moved to Postgres in T-13;
        // InMemoryPlanStore remains available to unit tests.
        services.AddSingleton<IPlanner, Planner>();

        // T-13: run persistence and the background worker. Registered after
        // DatabaseInitializer so migrations are applied before the worker starts.
        services.AddSingleton<IPlanStore, DbPlanStore>();
        services.AddSingleton<IRunStore, DbRunStore>();
        services.AddSingleton<IStepExecutor, RealStepExecutor>();
        services.AddSingleton<RunQueue>();
        // T-19: per-run abort signal wired from POST /api/runs/{id}/cancel to the worker.
        services.AddSingleton<RunCancellationRegistry>();
        services.AddHostedService<RunWorker>();

        // T-20: deliverable consolidation of completed runs.
        services.AddSingleton<IDeliverableStore, DbDeliverableStore>();
        services.AddSingleton<ISessionDeliverableStore, DbSessionDeliverableStore>();
        services.AddSingleton<IConsolidator, ReportConsolidator>();

        // T-23: token -> estimated USD cost from the configured price table (estimate only).
        services.AddSingleton<IRunCostEstimator, RunCostEstimator>();

        return services;
    }
}
