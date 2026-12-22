using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;
using Pgvector.EntityFrameworkCore;
using RagLab.Configuration;

namespace RagLab.Data;

/// <summary>
/// Lets `dotnet ef` build the RagDbContext model without starting the app:
/// embedding dimensions are pinned to the production default (768) at design time.
/// </summary>
public sealed class RagDbContextDesignFactory : IDesignTimeDbContextFactory<RagDbContext>
{
    public RagDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<RagDbContext>()
            .UseNpgsql("Host=localhost;Port=1;Database=design_time;Username=postgres", npgsql => npgsql.UseVector())
            .Options;
        return new RagDbContext(options, Options.Create(new LlmOptions()));
    }
}
