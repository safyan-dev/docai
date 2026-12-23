using System.Net.Http.Json;
using System.Text.Json;
using DocAI.Contracts;
using DocAI.Llm;
using DocAI.Search;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace DocAI.Evals;

public sealed record EvalOptions(
    bool Live,
    string Root,
    string GoldenPath,
    string? BaselinePath,
    bool WriteBaseline,
    bool Verbose);

public sealed record CaseRunResult(
    GoldenCase Case,
    bool Passed,
    IReadOnlyList<CheckResult> Checks,
    int BestRank,
    double TopScore,
    string Answer,
    int SourceCount,
    IReadOnlyList<int> SourceChunkIndexes,
    IReadOnlyList<string> Errors);

public sealed record EvalRunResult(
    IReadOnlyList<CaseRunResult> Cases,
    RetrievalMetrics Metrics,
    double PostConditionPassRate,
    int ChecksPassed,
    int ChecksTotal);

/// <summary>
/// Golden-set eval runner. Both modes host the REAL backend in-process over a real
/// Postgres+pgvector (Testcontainers) and drive the RAG path end-to-end through
/// POST /api/docs + POST /api/chat SSE:
///   - offline: LLM surface faked (FakeChatClient/FakeEmbeddingClient + lexical hashing
///     embeddings) — never calls a real LLM API; validates plumbing and the deterministic
///     post-conditions. Canned replies are built from each case's expected keywords, so the
///     answer-content check exercises wiring, not model quality (documented in README).
///   - live: real Gemini via the backend's OpenAI-compatible clients — the manual/nightly
///     lane that measures actual retrieval and answer quality.
/// </summary>
public static class EvalRunner
{
    public static async Task<int> RunAsync(EvalOptions options, TextWriter output)
    {
        var golden = GoldenSetFile.Load(options.GoldenPath);
        var docPath = Path.Combine(options.Root, golden.DocFile);
        if (!File.Exists(docPath))
        {
            await output.WriteLineAsync($"error: golden document '{golden.DocFile}' not found under {options.Root}");
            return 2;
        }

        await output.WriteLineAsync(
            $"DocAI golden-set eval — mode: {(options.Live ? "live (real LLM)" : "offline (fakes)")}, " +
            $"golden: {options.GoldenPath}, doc: {golden.DocFile}, cases: {golden.Cases.Length}");

        var docText = await File.ReadAllTextAsync(docPath);
        // The FAQ ships a trailing "## Test Questions" listing that quotes each golden question
        // verbatim; indexing it lets every question match itself (question leakage) and turns the
        // metrics into a tautology. The eval indexes the document content only — the golden
        // questions come from that section.
        var testQuestionsIndex = docText.IndexOf("## Test Questions", StringComparison.OrdinalIgnoreCase);
        if (testQuestionsIndex > 0) docText = docText[..testQuestionsIndex].TrimEnd() + "\n";

        await using var dbContainer = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();
        await dbContainer.StartAsync();

        var fakeChat = new FakeChatClient();
        var fakeEmbeddings = new FakeEmbeddingClient { DefaultVector = HashingEmbedder.Embed(" ") };

        // The backend's top-level `Program` is also declared as `Program` in the global namespace
        // of this project, so the type name cannot be referenced from here. WebApplicationFactory
        // only uses typeof(TEntryPoint).Assembly to locate the app + its real entry point, so any
        // backend type works — DocAI.Rag.TraceEvent pins it to the DocAI assembly.
        var factory = new WebApplicationFactory<DocAI.Rag.TraceEvent>()
            .WithWebHostBuilder(builder =>
            {
                // Explicit content root: Mvc.Testing's solution-based discovery maps the entry
                // assembly name to a "<root>/DocAI/" folder that does not exist here. The backend
                // project folder carries appsettings.json.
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
                    "error: live mode requires a real LLM key — set Llm:ApiKey (env Llm__ApiKey) in backend/appsettings.json");
                return 2;
            }

            if (!options.Live)
            {
                // Seed BEFORE upload: ingestion embeds the chunk texts, so the fake must already
                // know them. The chunk texts are reproduced with the same TokenChunker the
                // ingestion service uses, then re-verified against the stored chunks after upload.
                // IDF is built over the chunk corpus; questions are embedded with those stats.
                var chunkerTexts = new DocAI.Documents.TokenChunker().Split(docText);
                var embedder = new LexicalEmbedder(chunkerTexts);
                foreach (var text in chunkerTexts)
                    fakeEmbeddings.Vectors[text] = embedder.Embed(text);
                foreach (var goldenCase in golden.Cases)
                    fakeEmbeddings.Vectors[goldenCase.Question] = embedder.Embed(goldenCase.Question);
                fakeEmbeddings.DefaultVector = HashingEmbedder.Embed(" ");
            }

            var docId = await UploadDocumentAsync(client, docPath, docText, output);
            if (docId is null) return 2;

            var chunks = await FetchChunkTextsAsync(client, docId, output);
            if (chunks is null) return 2;

            if (!options.Live)
                SeedOfflineEmbeddings(chunks, golden, fakeEmbeddings);

            var result = await RunCasesAsync(client, golden, options, fakeChat, chunks, output);
            return await FinishAsync(result, golden, options, output);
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

    static async Task<string?> UploadDocumentAsync(HttpClient client, string docPath, string docText, TextWriter output)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(docText, System.Text.Encoding.UTF8, "text/markdown"),
            "file", Path.GetFileName(docPath));

        var response = await client.PostAsync("/api/docs", form);
        if (!response.IsSuccessStatusCode)
        {
            await output.WriteLineAsync($"error: upload failed with {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return null;
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(EvalDefaults.Json);
        var id = json.GetProperty("id").GetString();
        await output.WriteLineAsync($"uploaded '{Path.GetFileName(docPath)}' ({json.GetProperty("chunks").GetInt32()} chunks)");
        return id;
    }

    static async Task<List<string>?> FetchChunkTextsAsync(HttpClient client, string docId, TextWriter output)
    {
        var chunks = await client.GetFromJsonAsync<DocumentChunks>($"/api/docs/{docId}/chunks", EvalDefaults.Json);
        if (chunks is null || chunks.Chunks.Count == 0)
        {
            await output.WriteLineAsync("error: no chunks returned for the golden document");
            return null;
        }

        return chunks.Chunks.OrderBy(chunk => chunk.Index).Select(chunk => chunk.Text).ToList();
    }

    static void SeedOfflineEmbeddings(
        List<string> chunkTexts,
        GoldenSet golden,
        FakeEmbeddingClient embeddings)
    {
        foreach (var text in chunkTexts)
            embeddings.Vectors[text] = HashingEmbedder.Embed(text);
        foreach (var goldenCase in golden.Cases)
            embeddings.Vectors[goldenCase.Question] = HashingEmbedder.Embed(goldenCase.Question);
    }

    static string CannedReply(GoldenCase goldenCase) =>
        goldenCase.IsNoAnswer
            ? "I cannot find any information about that in the documents."
            : $"The answer is: {string.Join("; ", goldenCase.ExpectedAnswerContains.Length > 0
                ? goldenCase.ExpectedAnswerContains
                : ["the document covers this"])} [1]";

    static async Task<EvalRunResult> RunCasesAsync(
        HttpClient client,
        GoldenSet golden,
        EvalOptions options,
        FakeChatClient fakeChat,
        List<string> chunkTexts,
        TextWriter output)
    {
        var results = new List<CaseRunResult>();
        var checksPassed = 0;
        var checksTotal = 0;

        foreach (var goldenCase in golden.Cases)
        {
            var transcript = await AskAsync(client, goldenCase, options, fakeChat);
            var sources = transcript.Traces.FirstOrDefault()?.Sources ?? [];
            var checks = PostConditions.Evaluate(goldenCase, transcript.Answer, sources, golden.RefusalKeywords);
            var rank = Metrics.BestRank(sources, goldenCase.ExpectedSourceChunks, chunkTexts);
            var topScore = sources.Count > 0 ? sources[0].Score : 0.0;
            var passed = checks.All(check => check.Pass) && transcript.Errors.Count == 0;

            checksPassed += checks.Count(check => check.Pass);
            checksTotal += checks.Count;
            results.Add(new CaseRunResult(
                goldenCase,
                passed,
                checks,
                rank,
                topScore,
                transcript.Answer,
                sources.Count,
                sources.Select(source => chunkTexts.FindIndex(text =>
                    PostConditions.Normalize(text) == PostConditions.Normalize(source.Text))).ToList(),
                transcript.Errors));
        }

        var metrics = Metrics.Compute(results.Select(result =>
            new RetrievalOutcome(result.Case.IsNoAnswer, result.BestRank, result.TopScore)).ToList());

        return new EvalRunResult(
            results,
            metrics,
            checksTotal == 0 ? 1.0 : checksPassed / (double)checksTotal,
            checksPassed,
            checksTotal);
    }

    static async Task<ChatTranscript> AskAsync(HttpClient client, GoldenCase goldenCase, EvalOptions options, FakeChatClient fakeChat)
    {
        if (!options.Live) fakeChat.Reply = CannedReply(goldenCase);

        var response = await client.PostAsJsonAsync("/api/chat",
            new { sessionId = $"eval-{goldenCase.Id}", message = goldenCase.Question },
            EvalDefaults.Json);
        var body = await response.Content.ReadAsStringAsync();
        return SseParser.ParseChat(body);
    }

    static async Task<int> FinishAsync(EvalRunResult result, GoldenSet golden, EvalOptions options, TextWriter output)
    {
        await output.WriteLineAsync();
        await output.WriteLineAsync($"{"case",-10} {"type",-11} {"pass",-5} {"rank",4} {"topScore",8} {"checks",-8}");
        foreach (var caseResult in result.Cases)
        {
            await output.WriteLineAsync(
                $"{caseResult.Case.Id,-10} {caseResult.Case.Type,-11} {(caseResult.Passed ? "PASS" : "FAIL"),-5} " +
                $"{caseResult.BestRank,4} {caseResult.TopScore,8:F3} " +
                $"{caseResult.Checks.Count(check => check.Pass)}/{caseResult.Checks.Count,-8}");
            if (!caseResult.Passed || options.Verbose)
            {
                foreach (var check in caseResult.Checks.Where(check => !check.Pass))
                    await output.WriteLineAsync($"    FAIL {check.Detail}");
                foreach (var error in caseResult.Errors)
                    await output.WriteLineAsync($"    ERROR {error}");
                if (options.Verbose && caseResult.SourceCount > 0)
                {
                    await output.WriteLineAsync($"    sources: {string.Join(", ", caseResult.SourceChunkIndexes)}");
                    await output.WriteLineAsync($"    answer: {caseResult.Answer}");
                }
            }
        }

        await output.WriteLineAsync();
        await output.WriteLineAsync(
            $"metrics: hit@4={result.Metrics.HitAt4:F3} MRR={result.Metrics.Mrr:F3} " +
            $"false-retrieval={result.Metrics.FalseRetrievalRate:F3} " +
            $"(answerable={result.Metrics.AnswerableCases}, no-answer={result.Metrics.NoAnswerCases})");
        await output.WriteLineAsync(
            $"post-conditions: {result.ChecksPassed}/{result.ChecksTotal} checks passed ({result.PostConditionPassRate:F3})");

        var violations = Baseline.Violations(result.Metrics, result.PostConditionPassRate, EvalDefaults.Thresholds);
        foreach (var violation in violations)
            await output.WriteLineAsync($"threshold violation: {violation}");

        var baselinePath = options.BaselinePath ?? Path.Combine(options.Root, "evals", "baseline.json");
        if (options.WriteBaseline)
        {
            var stored = new StoredBaseline(
                result.Metrics.HitAt4,
                result.Metrics.Mrr,
                result.Metrics.FalseRetrievalRate,
                result.PostConditionPassRate,
                DateTimeOffset.UtcNow.ToString("O"));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(baselinePath))!);
            await File.WriteAllTextAsync(baselinePath, JsonSerializer.Serialize(stored, EvalDefaults.Json));
            await output.WriteLineAsync($"baseline written: {baselinePath}");
        }
        else if (File.Exists(baselinePath))
        {
            var stored = JsonSerializer.Deserialize<StoredBaseline>(File.ReadAllText(baselinePath), EvalDefaults.Json);
            if (stored is null)
            {
                await output.WriteLineAsync($"baseline unreadable: {baselinePath}");
                return 2;
            }

            foreach (var regression in Baseline.Regressions(result.Metrics, result.PostConditionPassRate, stored))
                await output.WriteLineAsync($"baseline regression: {regression}");
            violations = violations
                .Concat(Baseline.Regressions(result.Metrics, result.PostConditionPassRate, stored)
                    .Where(line => !violations.Contains(line)))
                .ToList();
            await output.WriteLineAsync($"baseline compared: {baselinePath}");
        }
        else
        {
            await output.WriteLineAsync($"no baseline at {baselinePath} — threshold gates only (--write-baseline stores one)");
        }

        var failedCases = result.Cases.Count(caseResult => !caseResult.Passed);
        await output.WriteLineAsync($"result: {result.Cases.Count - failedCases}/{result.Cases.Count} cases passed");

        return violations.Count == 0 && failedCases == 0 ? 0 : 1;
    }
}
