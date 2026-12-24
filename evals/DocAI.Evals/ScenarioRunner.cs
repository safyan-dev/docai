using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DocAI.Contracts;
using DocAI.Llm;
using DocAI.Orchestration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace DocAI.Evals;

public sealed record ScenarioOptions(
    bool Live,
    string Root,
    string ScenariosPath,
    string? BaselinePath,
    bool WriteBaseline,
    bool Verbose);

public sealed record ScenarioRunResult(
    ScenarioCase Scenario,
    bool Passed,
    IReadOnlyList<CheckResult> Checks,
    bool RunCompleted,
    int StepCount,
    string? DeliverableTitle);

/// <summary>
/// V1 showcase scenario harness: session ingest → report SSE → session deliverable,
/// then deterministic structural checks via <see cref="ScenarioChecks"/>.
/// Modes mirror T-30's EvalRunner:
///   - offline: LLM surface faked (ScenarioChatClient / FakeEmbeddingClient + lexical
///     hashing embeddings). The canned replies are realistic reports; they still flow
///     through the real Planner/StepRunner/DeliverableBuilder/CitationVerifier pipeline,
///     so the checks validate the loop's structure, not model quality.
///   - live: real Gemini via the backend's OpenAI-compatible clients (manual/nightly lane).
/// Exit codes: 0 = all scenarios pass, 1 = failing scenario or baseline regression, 2 = environment error.
/// </summary>
public static class ScenarioRunner
{
    const int OfflineRunTimeoutSeconds = 30;
    const int LiveRunTimeoutSeconds = 180;

    public static async Task<int> RunAsync(ScenarioOptions options, TextWriter output)
    {
        var scenarios = ScenarioSetFile.Load(options.ScenariosPath);

        await output.WriteLineAsync(
            $"DocAI showcase scenarios — mode: {(options.Live ? "live (real LLM)" : "offline (fakes)")}, " +
            $"set: {scenarios.Name}, scenarios: {scenarios.Scenarios.Length}");

        await using var dbContainer = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();
        await dbContainer.StartAsync();

        var fakeChat = new ScenarioChatClient();
        var fakeEmbeddings = new FakeEmbeddingClient { DefaultVector = HashingEmbedder.Embed(" ") };

        // Same entry-point pinning trick as T-30: the backend's top-level Program cannot be
        // named here; WebApplicationFactory only needs any backend type for its assembly.
        var factory = new WebApplicationFactory<DocAI.Rag.TraceEvent>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseContentRoot(Path.Combine(options.Root, "backend"));
                builder.UseSetting("ConnectionStrings:Postgres", dbContainer.GetConnectionString());
                builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Warning");
                builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command", "None");
                builder.UseSetting("Logging:LogLevel:Microsoft.Hosting.Lifetime", "Warning");
                builder.UseSetting("Llm:EmbeddingDimensions", options.Live ? "768" : HashingEmbedder.Dimensions.ToString());
                builder.UseEnvironment(options.Live ? "Production" : "Development");
                if (!options.Live)
                    builder.ConfigureTestServices(services =>
                    {
                        services.AddSingleton<IChatClient>(fakeChat);
                        services.AddSingleton<IEmbeddingClient>(fakeEmbeddings);
                    });
            });

        try
        {
            using var client = factory.CreateClient();
            var health = await client.GetAsync("/health");
            if (!health.IsSuccessStatusCode)
            {
                await output.WriteLineAsync($"error: backend /health failed with {(int)health.StatusCode}");
                return 2;
            }

            if (options.Live && !RealLlmConfigured(factory.Services))
            {
                await output.WriteLineAsync(
                    "error: live mode requires a real LLM key — set Llm:ApiKey (env Llm__ApiKey) in backend/appsettings.json; " +
                    "then run: dotnet run --project evals/DocAI.Evals -- --scenarios --live");
                return 2;
            }

            var results = await RunScenariosAsync(client, scenarios, options, fakeChat, fakeEmbeddings, output);
            return await FinishAsync(results, scenarios, options, output);
        }
        finally
        {
            await factory.DisposeAsync();
        }
    }

    static bool RealLlmConfigured(IServiceProvider services)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var apiKey = configuration["Llm:ApiKey"];
        return !string.IsNullOrWhiteSpace(apiKey) && apiKey != "your_api_key_here";
    }

    static async Task<List<ScenarioRunResult>> RunScenariosAsync(
        HttpClient client,
        ScenarioSet scenarios,
        ScenarioOptions options,
        ScenarioChatClient fakeChat,
        FakeEmbeddingClient fakeEmbeddings,
        TextWriter output)
    {
        var results = new List<ScenarioRunResult>();
        var timeout = TimeSpan.FromSeconds(options.Live ? LiveRunTimeoutSeconds : OfflineRunTimeoutSeconds);

        foreach (var scenario in scenarios.Scenarios)
        {
            results.Add(await RunScenarioAsync(client, scenario, options, fakeChat, fakeEmbeddings, timeout, output));
        }

        return results;
    }

    static async Task<ScenarioRunResult> RunScenarioAsync(
        HttpClient client,
        ScenarioCase scenario,
        ScenarioOptions options,
        ScenarioChatClient fakeChat,
        FakeEmbeddingClient fakeEmbeddings,
        TimeSpan timeout,
        TextWriter output)
    {
        var checks = new List<CheckResult>();
        try
        {
            var sessionId = await CreateSessionAsync(client);
            var (docIds, chunkCounts) = await UploadSessionDocumentsAsync(client, sessionId, scenario.Docs, output);
            await WaitSessionDocumentsReadyAsync(client, sessionId, timeout);

            var (sourceNumbers, sourceCount) = SourceNumbers(scenario.Docs, chunkCounts);

            if (!options.Live)
                SeedOfflineEmbeddings(scenario, fakeEmbeddings, client);

            fakeChat.BeginScenario(
                Substitute(scenario.StepReply, docIds, sourceNumbers),
                Substitute(scenario.ConsolidatorReply, docIds, sourceNumbers));

            var report = await RunSessionReportAsync(client, sessionId, scenario.Task, timeout);
            checks.Add(report.Error is null
                ? CheckResult.Ok()
                : CheckResult.Fail($"report pipeline error: {report.Error}"));

            if (report.ReportId is null)
            {
                checks.Add(CheckResult.Fail("report SSE ended without a deliverable"));
                return new ScenarioRunResult(scenario, false, checks, false, 0, null);
            }

            var deliverable = await client.GetFromJsonAsync<JsonElement>(
                $"/api/sessions/{sessionId}/reports/{report.ReportId}/deliverable", EvalDefaults.Json);

            var content = deliverable.GetProperty("markdown").GetString() ?? report.Markdown ?? "";
            var verification = ToVerification(deliverable);
            var sources = ToSourceEntries(deliverable);
            var config = scenario.Checks;
            var entries = ScenarioChecks.ParseListEntries(content);
            var differenceEntries = ScenarioChecks.DifferenceEntries(entries, config.DifferenceMarkers);

            checks.Add(ScenarioChecks.DifferenceCountMatches(entries, config.DifferenceMarkers, config.ExpectedDifferences));
            checks.Add(ScenarioChecks.EntriesCiteBothDocs(differenceEntries, sources, config.RequiredDocNames));
            checks.Add(ScenarioChecks.NoInventedClauses(differenceEntries, ScenarioChecks.Body(content), config.ClauseMarkers, config.ForbiddenClauseMarkers));
            checks.Add(ScenarioChecks.ConflictFlaggedWithBothValues(content, verification, config.ConflictValues, config.MinConflicting));
            checks.Add(ScenarioChecks.FindingsPresent(content, verification, config.MinFindings));
            if (config.RequireAllCited)
                checks.Add(ScenarioChecks.AllClaimsCited(content, sourceCount));
            checks.Add(ScenarioChecks.LegendConsistent(verification));

            return new ScenarioRunResult(
                scenario,
                checks.All(check => check.Pass),
                checks,
                report.Error is null,
                report.Stages,
                deliverable.TryGetProperty("title", out var title) ? title.GetString() : null);
        }
        catch (Exception exception)
        {
            checks.Add(CheckResult.Fail($"scenario error: {exception.Message}"));
            return new ScenarioRunResult(scenario, false, checks, false, 0, null);
        }
    }

    static async Task<string> CreateSessionAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/sessions", content: null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(EvalDefaults.Json))
            .GetProperty("id").GetString()!;
    }

    static async Task<(List<string> DocIds, Dictionary<string, int> ChunkCounts)> UploadSessionDocumentsAsync(
        HttpClient client,
        string sessionId,
        ScenarioDoc[] docs,
        TextWriter output)
    {
        using var form = new MultipartFormDataContent();
        foreach (var doc in docs)
            form.Add(new StringContent(doc.Content, Encoding.UTF8, "text/markdown"), "files", doc.Name);

        var response = await client.PostAsync($"/api/sessions/{sessionId}/documents", form);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"session upload failed with {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(EvalDefaults.Json);
        var docIds = new List<string>();
        var chunkCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in json.GetProperty("documents").EnumerateArray())
        {
            var name = row.GetProperty("name").GetString()!;
            docIds.Add(row.GetProperty("id").GetString()!);
            chunkCounts[name] = row.TryGetProperty("chunks", out var chunks) ? chunks.GetInt32() : 1;
            await output.WriteLineAsync($"  uploaded {name} ({chunkCounts[name]} chunks)");
        }

        return (docIds, chunkCounts);
    }

    static async Task WaitSessionDocumentsReadyAsync(HttpClient client, string sessionId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var rows = await client.GetFromJsonAsync<JsonElement>($"/api/sessions/{sessionId}/documents", EvalDefaults.Json);
            var allReady = true;
            foreach (var row in rows.EnumerateArray())
            {
                var status = row.GetProperty("status").GetString();
                if (status == "failed")
                    throw new InvalidOperationException($"document '{row.GetProperty("name").GetString()}' failed ingest");
                if (status != "ready") allReady = false;
            }

            if (allReady) return;
            await Task.Delay(100);
        }

        throw new TimeoutException($"session {sessionId} documents did not reach ready within {timeout.TotalSeconds:0}s");
    }

    sealed record SessionReportResult(string? ReportId, string? Markdown, string? Error, int Stages);

    static async Task<SessionReportResult> RunSessionReportAsync(
        HttpClient client, string sessionId, string message, TimeSpan timeout)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/sessions/{sessionId}/report")
        {
            Content = JsonContent.Create(new { message }, options: EvalDefaults.Json),
        };
        using var cts = new CancellationTokenSource(timeout);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (!response.IsSuccessStatusCode)
            return new SessionReportResult(null, null, await response.Content.ReadAsStringAsync(), 0);

        string? reportId = null;
        string? markdown = null;
        string? error = null;
        var stages = 0;
        using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);
        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            if (line is null || !line.StartsWith("data: ", StringComparison.Ordinal)) continue;

            var ev = JsonSerializer.Deserialize<JsonElement>(line["data: ".Length..], EvalDefaults.Json);
            var type = ev.GetProperty("type").GetString();
            if (type == "stage") stages++;
            if (type == "done")
            {
                reportId = ev.GetProperty("reportId").GetString();
                markdown = ev.TryGetProperty("markdown", out var md) ? md.GetString() : null;
            }

            if (type == "error")
                error = ev.TryGetProperty("message", out var messageEl) ? messageEl.GetString() : "report error";
        }

        return new SessionReportResult(reportId, markdown, error, stages);
    }

    /// <summary>
    /// Reproduces ReportConsolidator.CollectSources' numbering: sources run across the
    /// plan's documents in declared order, chunk indexes ascending within each document.
    /// The canned replies reference documents through {{src:NAME}} placeholders, which the
    /// substitution expands to that document's source numbers.
    /// </summary>
    static (Dictionary<string, string> SourceNumbers, int Total) SourceNumbers(
        ScenarioDoc[] docs, Dictionary<string, int> chunkCounts)
    {
        var sourceNumbers = new Dictionary<string, string>(StringComparer.Ordinal);
        var next = 1;
        foreach (var doc in docs)
        {
            var chunks = chunkCounts.TryGetValue(doc.Name, out var count) ? Math.Max(count, 1) : 1;
            var numbers = Enumerable.Range(next, chunks);
            sourceNumbers[doc.Name] = string.Join("] [", numbers);
            next += chunks;
        }

        return (sourceNumbers, next - 1);
    }

    /// <summary>Expands the canned-reply templates: {docIds} → the uploaded id list, {{src:NAME}} → that document's source numbers.</summary>
    static string Substitute(string template, List<string> docIds, Dictionary<string, string> sourceNumbers)
    {
        var result = template.Replace("{docIds}", string.Join(",", docIds.Select(id => $"\"{id}\"")));
        foreach (var (name, numbers) in sourceNumbers)
            result = result.Replace($"{{{{src:{name}}}}}", numbers);
        return result;
    }

    static void SeedOfflineEmbeddings(ScenarioCase scenario, FakeEmbeddingClient fakeEmbeddings, HttpClient client)
    {
        var corpusTexts = scenario.Docs
            .SelectMany(doc => new DocAI.Documents.TokenChunker().Split(doc.Content))
            .ToList();
        var embedder = new LexicalEmbedder(corpusTexts);
        foreach (var text in corpusTexts)
            fakeEmbeddings.Vectors[text] = embedder.Embed(text);
    }

    static DeliverableVerificationSummary ToVerification(JsonElement deliverable)
    {
        var referencesJson = deliverable.GetProperty("referencesJson").GetString() ?? "{}";
        var root = JsonSerializer.Deserialize<JsonElement>(referencesJson, EvalDefaults.Json);
        var verification = root.GetProperty("verification");
        return new DeliverableVerificationSummary(
            Total: verification.GetProperty("total").GetInt32(),
            Verified: verification.GetProperty("verified").GetInt32(),
            Unverified: verification.GetProperty("unverified").GetInt32(),
            Conflicting: verification.GetProperty("conflicting").GetInt32());
    }

    static List<DeliverableSourceEntry> ToSourceEntries(JsonElement deliverable)
    {
        var sources = new List<DeliverableSourceEntry>();
        var referencesJson = deliverable.GetProperty("referencesJson").GetString() ?? "{}";
        var root = JsonSerializer.Deserialize<JsonElement>(referencesJson, EvalDefaults.Json);
        if (!root.TryGetProperty("sources", out var references) || references.ValueKind != JsonValueKind.Array)
            return sources;

        foreach (var source in references.EnumerateArray())
        {
            sources.Add(new DeliverableSourceEntry(
                N: source.GetProperty("n").GetInt32(),
                DocId: source.TryGetProperty("docId", out var docId) ? docId.GetString() ?? "" : "",
                DocName: source.TryGetProperty("docName", out var docName) ? docName.GetString() ?? "" : "",
                ChunkIndex: source.TryGetProperty("chunkIndex", out var chunkIndex) ? chunkIndex.GetInt32() : 0,
                CitedBy: []));
        }

        return sources;
    }

    static async Task<int> FinishAsync(
        List<ScenarioRunResult> results,
        ScenarioSet scenarios,
        ScenarioOptions options,
        TextWriter output)
    {
        await output.WriteLineAsync();
        await output.WriteLineAsync($"{"scenario",-6} {"title",-26} {"pass",-5} {"report",-6} {"stages",-6} {"checks",-8}");
        foreach (var result in results)
        {
            await output.WriteLineAsync(
                $"{result.Scenario.Id,-6} {result.Scenario.Title,-26} {(result.Passed ? "PASS" : "FAIL"),-5} " +
                $"{(result.RunCompleted ? "ok" : "failed"),-6} {result.StepCount,-6} " +
                $"{result.Checks.Count(check => check.Pass)}/{result.Checks.Count,-8}");
            if (!result.Passed || options.Verbose)
            {
                foreach (var check in result.Checks.Where(check => !check.Pass))
                    await output.WriteLineAsync($"    FAIL {check.Detail}");
                if (options.Verbose)
                    foreach (var check in result.Checks.Where(check => check.Pass && check.Detail is not null))
                        await output.WriteLineAsync($"    ok {check.Detail}");
            }
        }

        var completedRuns = results.Count(result => result.RunCompleted);
        var checksPassed = results.Sum(result => result.Checks.Count(check => check.Pass));
        var checksTotal = results.Sum(result => result.Checks.Count);
        var failed = results.Count(result => !result.Passed);

        await output.WriteLineAsync();
        await output.WriteLineAsync(
            $"process: {completedRuns}/{results.Count} reports completed " +
            $"(completion rate {completedRuns / (double)Math.Max(1, results.Count):F2}), " +
            $"{results.Sum(result => result.StepCount)} report stages observed");

        var baselinePath = options.BaselinePath ?? Path.Combine(options.Root, "evals", "scenarios-baseline.json");
        var current = results.Select(result => new StoredScenarioResult(
            result.Scenario.Id,
            result.Passed,
            result.Checks.Count(check => check.Pass),
            result.Checks.Count)).ToList();

        List<string> violations = [];
        if (failed > 0)
            violations.Add($"{failed} scenario(s) failed their structural checks");

        if (options.WriteBaseline)
        {
            var stored = new StoredScenarioBaseline(current, DateTimeOffset.UtcNow.ToString("O"));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(baselinePath))!);
            await File.WriteAllTextAsync(baselinePath, JsonSerializer.Serialize(stored, EvalDefaults.Json));
            await output.WriteLineAsync($"baseline written: {baselinePath}");
        }
        else if (File.Exists(baselinePath))
        {
            var stored = JsonSerializer.Deserialize<StoredScenarioBaseline>(File.ReadAllText(baselinePath), EvalDefaults.Json);
            if (stored is null)
            {
                await output.WriteLineAsync($"baseline unreadable: {baselinePath}");
                return 2;
            }

            var regressions = ScenarioBaseline.Regressions(current, stored);
            foreach (var regression in regressions)
            {
                await output.WriteLineAsync($"baseline regression: {regression}");
                if (!violations.Contains(regression)) violations.Add(regression);
            }

            await output.WriteLineAsync($"baseline compared: {baselinePath}");
        }
        else
        {
            await output.WriteLineAsync($"no baseline at {baselinePath} — pass gate only (--write-baseline stores one)");
        }

        await output.WriteLineAsync($"structural checks: {checksPassed}/{checksTotal} passed ({scenarios.Name})");
        await output.WriteLineAsync($"result: {results.Count - failed}/{results.Count} scenarios passed");

        return violations.Count == 0 ? 0 : 1;
    }
}
