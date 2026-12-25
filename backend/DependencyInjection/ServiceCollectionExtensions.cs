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
                .ConfigureWarnings(warnings =>
                    warnings.Ignore(RelationalEventId.PendingModelChangesWarning)));
        services.AddHostedService<DatabaseInitializer>();

        if (configuration.GetValue<bool>($"{LlmOptions.SectionName}:UseTestFakes"))
        {
            services.AddSingleton<IChatClient, DevFakeChatClient>();
            services.AddSingleton<IEmbeddingClient, DevFakeEmbeddingClient>();
        }
        else
        {
            services.AddHttpClient<IChatClient, OpenAiCompatibleChatClient>();
            services.AddHttpClient<IEmbeddingClient, OpenAiCompatibleEmbeddingClient>();
        }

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

        services.AddSingleton<ITool, SearchDocsTool>();
        services.AddSingleton<ITool, ReadDocChunkTool>();
        services.AddSingleton<ITool, SummarizeTool>();
        services.AddSingleton<IToolRegistry>(sp => new ToolRegistry(
            sp.GetServices<ITool>(),
            sp.GetService<ILogger<ToolRegistry>>()));
        services.AddSingleton<ISessionDeliverableStore, DbSessionDeliverableStore>();

        return services;
    }
}