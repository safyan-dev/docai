using System.Diagnostics;
using Testcontainers.PostgreSql;

namespace DocAI.E2eHost;

public static class E2eHostRunner
{
    static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    static string BackendProject => Path.Combine(RepoRoot, "backend", "DocAI.csproj");

    public static async Task Main(string[] args)
    {
        const string url = "http://127.0.0.1:5080";

        await using var pg = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();
        await pg.StartAsync();

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"run --project \"{BackendProject}\" --no-launch-profile",
            WorkingDirectory = RepoRoot,
            UseShellExecute = false,
        };
        psi.Environment["ConnectionStrings__Postgres"] = pg.GetConnectionString();
        psi.Environment["Llm__UseTestFakes"] = "true";
        psi.Environment["Llm__EmbeddingDimensions"] = "3";
        psi.Environment["Llm__TestFakeReportWriterPauseMs"] = "4000";
        psi.Environment["ASPNETCORE_URLS"] = url;

        using var backend = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start backend for E2E.");

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

        for (var attempt = 0; attempt < 60; attempt++)
        {
            if (stop.IsCancellationRequested)
                break;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
                var health = await http.GetAsync($"{url}/health", stop.Token);
                if (health.IsSuccessStatusCode)
                {
                    Console.WriteLine($"E2E host at {url} (fake LLM, Testcontainers Postgres). Backend PID {backend.Id}");
                    break;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Backend still starting
            }

            if (backend.HasExited)
                throw new InvalidOperationException($"Backend exited during startup (code {backend.ExitCode}).");

            await Task.Delay(1000, stop.Token);
        }

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token).ConfigureAwait(false);
        }
        finally
        {
            if (!backend.HasExited)
            {
                backend.Kill(entireProcessTree: true);
                await backend.WaitForExitAsync();
            }
        }
    }
}