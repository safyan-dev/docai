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
/// T-32: end-to-end showcase scenario harness. Drives the REAL delegation pipeline
/// (POST /api/docs → POST /api/tasks → submit → approve → runs → GET /api/runs/{id}
/// → GET /api/runs/{id}/deliverable, with SSE events) for each scenario, then applies
/// the deterministic structural checks of <see cref="ScenarioChecks"/> to the deliverable.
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
            // 1. Upload the scenario's document set.
            var docIds = new List<string>();
            var chunkCounts = new Dictionary<string, int>();
            foreach (var doc in scenario.Docs)
            {
                var (id, chunks) = await UploadDocumentAsync(client, doc, output);
                if (id is null) throw new InvalidOperationException($"upload failed for '{doc.Name}'");
                docIds.Add(id);
                chunkCounts[doc.Name] = chunks;
            }

            var (sourceNumbers, sourceCount) = SourceNumbers(scenario.Docs, chunkCounts);

            // 2. Offline only: seed embeddings for the chunk texts (the ingestion embeds the
            //    same texts) so the lexical fake retrieves real content.
            if (!options.Live)
                SeedOfflineEmbeddings(scenario, fakeEmbeddings, client);

            // 3. Delegate: plan → submit → approve → run.
            fakeChat.BeginScenario(
                Substitute(scenario.PlanReply, docIds, sourceNumbers),
                Substitute(scenario.StepReply, docIds, sourceNumbers),
                Substitute(scenario.ConsolidatorReply, docIds, sourceNumbers));

            var created = await client.PostAsJsonAsync("/api/tasks",
                new { task = scenario.Task, documentIds = docIds }, EvalDefaults.Json);
            if (!created.IsSuccessStatusCode)
                throw new InvalidOperationException($"POST /api/tasks failed with {(int)created.StatusCode}: {await created.Content.ReadAsStringAsync()}");
            var createdJson = await created.Content.ReadFromJsonAsync<JsonElement>(EvalDefaults.Json);
            var planId = createdJson.GetProperty("planId").GetString()!;

            if (!options.Live)
                SeedStepInstructionEmbeddings(createdJson, fakeEmbeddings);

            var submitted = await client.PostAsJsonAsync($"/api/plans/{planId}/submit", new { });
            submitted.EnsureSuccessStatusCode();
            var approved = await client.PostAsJsonAsync($"/api/plans/{planId}/approve", new { approvedBy = "scenario-gate" });
            approved.EnsureSuccessStatusCode();

            var runStarted = await client.PostAsJsonAsync($"/api/plans/{planId}/runs", new { });
            if (!runStarted.IsSuccessStatusCode)
                throw new InvalidOperationException($"POST /api/plans/{planId}/runs failed with {(int)runStarted.StatusCode}: {await runStarted.Content.ReadAsStringAsync()}");
            var runId = (await runStarted.Content.ReadFromJsonAsync<JsonElement>(EvalDefaults.Json)).GetProperty("runId").GetString()!;

            // 4. Poll the run to a terminal state, then capture its event stream.
            var run = await WaitForTerminalRunAsync(client, runId, timeout);
            var events = await ReadRunEventsAsync(client, runId);
            var runView = ToRunView(run);

            // 5. Fetch the deliverable (persisted asynchronously after consolidation).
            var deliverable = await WaitForDeliverableAsync(client, runId, timeout);

            // 6. Deterministic checks: process gates + structural gates on the deliverable.
            checks.AddRange(ScenarioChecks.ProcessChecks(runView));
            checks.Add(ScenarioChecks.EventsWellOrdered(events));

            if (deliverable is { } deliverableJson)
            {
                var content = deliverableJson.GetProperty("content").GetString() ?? "";
                var verification = ToVerification(deliverableJson);
                var sources = ToSourceEntries(deliverableJson);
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
                    runView.Status == "completed",
                    runView.Executions.Count,
                    deliverableJson.TryGetProperty("title", out var title) ? title.GetString() : null);
            }

            checks.Add(CheckResult.Fail("no deliverable was produced for the completed run"));
            return new ScenarioRunResult(scenario, false, checks, runView.Status == "completed", runView.Executions.Count, null);
        }
        catch (Exception exception)
        {
            checks.Add(CheckResult.Fail($"scenario error: {exception.Message}"));
            return new ScenarioRunResult(scenario, false, checks, false, 0, null);
        }
    }

    static async Task<(string? Id, int Chunks)> UploadDocumentAsync(HttpClient client, ScenarioDoc doc, TextWriter output)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(doc.Content, Encoding.UTF8, "text/markdown"), "file", doc.Name);

        var response = await client.PostAsync("/api/docs", form);
        if (!response.IsSuccessStatusCode)
        {
            await output.WriteLineAsync($"error: upload of '{doc.Name}' failed with {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (null, 0);
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(EvalDefaults.Json);
        return (json.GetProperty("id").GetString(), json.GetProperty("chunks").GetInt32());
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

    static void SeedStepInstructionEmbeddings(JsonElement createdJson, FakeEmbeddingClient fakeEmbeddings)
    {
        if (!createdJson.TryGetProperty("plan", out var plan) || !plan.TryGetProperty("steps", out var steps)) return;
        var embedder = new LexicalEmbedder(
            fakeEmbeddings.Vectors.Keys.Where(key => key.Length > 0));
        foreach (var step in steps.EnumerateArray())
        {
            if (step.TryGetProperty("instruction", out var instruction))
                fakeEmbeddings.Vectors[instruction.GetString() ?? ""] = embedder.Embed(instruction.GetString() ?? "");
        }
    }

    static async Task<JsonElement> WaitForTerminalRunAsync(HttpClient client, string runId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var run = await client.GetFromJsonAsync<JsonElement>($"/api/runs/{runId}", EvalDefaults.Json);
            var status = run.GetProperty("status").GetString();
            if (status is "completed" or "failed" or "cancelled") return run;
            await Task.Delay(100);
        }

        throw new TimeoutException($"run {runId} did not reach a terminal state within {timeout.TotalSeconds:0}s");
    }

    static async Task<JsonElement?> WaitForDeliverableAsync(HttpClient client, string runId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var response = await client.GetAsync($"/api/runs/{runId}/deliverable");
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadFromJsonAsync<JsonElement>(EvalDefaults.Json);
            if (DateTime.UtcNow + TimeSpan.FromSeconds(1) > deadline) break;
            await Task.Delay(100);
        }

        return null;
    }

    /// <summary>Reads the run's SSE stream until the deliverable event (then cancels the subscription).</summary>
    static async Task<List<(long Sequence, string Type)>> ReadRunEventsAsync(HttpClient client, string runId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{runId}/events");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();

        var events = new List<(long, string)>();
        using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync();
            if (line is null || !line.StartsWith("data: ", StringComparison.Ordinal)) continue;

            try
            {
                var envelope = JsonSerializer.Deserialize<JsonElement>(line["data: ".Length..]);
                var type = envelope.GetProperty("type").GetString() ?? "";
                var sequence = envelope.GetProperty("sequence").GetInt64();
                events.Add((sequence, type));
                if (type == "deliverable") break;
            }
            catch (JsonException)
            {
                // Malformed frame: skip (the payload check surface is the run state).
            }
        }

        return events;
    }

    static ScenarioRunView ToRunView(JsonElement run)
    {
        var executions = new List<ScenarioExecutionView>();
        if (run.TryGetProperty("executions", out var executionArray) && executionArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var execution in executionArray.EnumerateArray())
            {
                executions.Add(new ScenarioExecutionView(
                    execution.TryGetProperty("stepId", out var stepId) ? stepId.GetString() ?? "" : "",
                    execution.TryGetProperty("status", out var status) ? status.GetString() ?? "" : ""));
            }
        }

        return new ScenarioRunView(
            run.GetProperty("status").GetString() ?? "",
            run.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String ? error.GetString() : null,
            executions);
    }

    static DeliverableVerificationSummary ToVerification(JsonElement deliverable)
    {
        var verification = deliverable.GetProperty("verification");
        return new DeliverableVerificationSummary(
            Total: verification.GetProperty("total").GetInt32(),
            Verified: verification.GetProperty("verified").GetInt32(),
            Unverified: verification.GetProperty("unverified").GetInt32(),
            Conflicting: verification.GetProperty("conflicting").GetInt32());
    }

    static List<DeliverableSourceEntry> ToSourceEntries(JsonElement deliverable)
    {
        var sources = new List<DeliverableSourceEntry>();
        if (deliverable.TryGetProperty("references", out var references) && references.ValueKind == JsonValueKind.Array)
        {
            foreach (var source in references.EnumerateArray())
            {
                sources.Add(new DeliverableSourceEntry(
                    N: source.GetProperty("n").GetInt32(),
                    DocId: source.TryGetProperty("docId", out var docId) ? docId.GetString() ?? "" : "",
                    DocName: source.TryGetProperty("docName", out var docName) ? docName.GetString() ?? "" : "",
                    ChunkIndex: source.TryGetProperty("chunkIndex", out var chunkIndex) ? chunkIndex.GetInt32() : 0,
                    CitedBy: []));
            }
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
        await output.WriteLineAsync($"{"scenario",-6} {"title",-26} {"pass",-5} {"run",-6} {"steps",-6} {"checks",-8}");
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
            $"process: {completedRuns}/{results.Count} runs completed " +
            $"(completion rate {completedRuns / (double)Math.Max(1, results.Count):F2}), " +
            $"{results.Sum(result => result.StepCount)} steps executed");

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
