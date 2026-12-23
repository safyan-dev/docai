using System.Net.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DocAI.Contracts;
using DocAI.Data;
using DocAI.Llm;
using DocAI.Orchestration;
using DocAI.Search;
using Testcontainers.PostgreSql;
using Xunit;

namespace DocAI.IntegrationTests;

/// <summary>
/// Swappable chat client: tests assign <see cref="Inner"/> per test scenario while the
/// app keeps a single IChatClient registration.
/// </summary>
public sealed class MutableChatClient : IChatClient
{
    public IChatClient Inner { get; set; } = new FakeChatClient();

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        => Inner.CompleteAsync(messages, cancellationToken);

    public Task<ChatCompletion> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        bool jsonMode,
        CancellationToken cancellationToken = default)
        => Inner.CompleteAsync(messages, tools, jsonMode, cancellationToken);

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        => Inner.StreamAsync(messages, cancellationToken);

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        CancellationToken cancellationToken = default)
        => Inner.StreamAsync(messages, tools, cancellationToken);
}

/// <summary>
/// ONE WebApplicationFactory host + one pgvector container shared by the entire
/// integration collection. WebApplicationFactory resolves the app host through a
/// process-wide static diagnostic listener, so building several factories for the
/// same entry point makes later factories capture the first host's services —
/// observed as cross-container connection and embedding-dimension failures.
/// A single shared host with per-test mutable fakes avoids the race entirely.
/// Use <see cref="ResetAsync"/> at the start of each test class (IAsyncLifetime).
/// </summary>
[CollectionDefinition("Integration", DisableParallelization = true)]
public sealed class IntegrationCollection : ICollectionFixture<DocAIApp>;

public sealed class DocAIApp : IAsyncLifetime
{
    readonly PostgreSqlContainer dbContainer = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .Build();

    WebApplicationFactory<Program> factory = null!;

    public MutableChatClient Chat { get; } = new();
    public FakeEmbeddingClient FakeEmbeddings { get; } = new() { DefaultVector = [1f, 0f, 0f] };
    public RecordingEmbeddingClient Embeddings { get; private set; } = null!;
    public MutableStepExecutor StepExecutor { get; } = new();
    public HttpClient Client { get; private set; } = null!;

    public IServiceProvider Services => factory.Services;

    /// <summary>Raw connection string for the shared pgvector server (points at the app database).</summary>
    public string PostgresConnectionString => dbContainer.GetConnectionString();

    public async Task InitializeAsync()
    {
        await dbContainer.StartAsync();
        Embeddings = new RecordingEmbeddingClient(FakeEmbeddings);
        factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:Postgres", dbContainer.GetConnectionString());
                builder.UseSetting("Llm:EmbeddingDimensions", "3");
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IChatClient>(Chat);
                    services.AddSingleton<IEmbeddingClient>(Embeddings);
                    services.AddSingleton<IStepExecutor>(StepExecutor);
                });
            });
        Client = factory.CreateClient();
        var health = await Client.GetAsync("/health");
        health.EnsureSuccessStatusCode();
    }

    /// <summary>Truncates all tables and resets fakes so each test class starts clean.</summary>
    public async Task ResetAsync()
    {
        var dbFactory = Services.GetRequiredService<IDbContextFactory<RagDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE documents, chunks, chat_sessions, chat_messages, plans, runs, agent_executions, deliverables CASCADE");
        FakeEmbeddings.Vectors.Clear();
        Embeddings.BatchSizes.Clear();
        Chat.Inner = new FakeChatClient();
        // KI-01b: without this, a token-less executor swapped in by an earlier test
        // class leaks into later classes (intermittent promptTokens = 0 failures).
        StepExecutor.Inner = new NoOpStepExecutor();
    }

    public async Task DisposeAsync()
    {
        if (factory is not null) await factory.DisposeAsync();
        await dbContainer.DisposeAsync();
    }
}

/// <summary>Swappable step executor: tests assign <see cref="Inner"/> per scenario; defaults to the canned NoOp.</summary>
public sealed class MutableStepExecutor : IStepExecutor
{
    public IStepExecutor Inner { get; set; } = new NoOpStepExecutor();

    public Task<StepExecutionResult> ExecuteAsync(PlanStep step, AgentExecutionRecord execution, StepFailureContext? priorFailure = null, CancellationToken cancellationToken = default)
        => Inner.ExecuteAsync(step, execution, priorFailure, cancellationToken);
}
