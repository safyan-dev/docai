using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RagLab.Configuration;

namespace RagLab.Data;

public sealed class DatabaseInitializer(
    IDbContextFactory<RagDbContext> dbFactory,
    IOptions<LlmOptions> llmOptions) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("CREATE EXTENSION IF NOT EXISTS vector", cancellationToken);
        MigrationEmbeddingDimensions.Current = llmOptions.Value.EmbeddingDimensions;
        await db.Database.MigrateAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
