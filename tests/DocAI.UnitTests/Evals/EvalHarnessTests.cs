using DocAI.Evals;
using DocAI.Rag;

namespace DocAI.UnitTests;

// T-30: pure-function tests for the golden-set eval harness logic
// (deterministic post-conditions, retrieval metrics, baseline gates, SSE parsing).
// No HTTP, no DB, no LLM — everything below runs offline in microseconds.
public sealed class CitationExtractionTests
{
    [Fact]
    public void Extracts_distinct_citations_in_order()
    {
        var citations = PostConditions.ExtractCitations("A [2] and [1] again [2] plus [12].");
        Assert.Equal([2, 1, 12], citations);
    }

    [Fact]
    public void Ignores_non_citation_brackets()
    {
        var citations = PostConditions.ExtractCitations("[abc] is not a citation, [] is empty.");
        Assert.Empty(citations);
    }

    [Fact]
    public void Zero_is_extracted_but_never_resolves_to_1_based_sources()
    {
        var citations = PostConditions.ExtractCitations("Array syntax [0] is a numeric bracket.");
        Assert.Equal([0], citations);
        Assert.False(PostConditions.CitationsResolve("Array syntax [0].", sourceCount: 3).Pass);
    }

    [Fact]
    public void Empty_answer_has_no_citations()
    {
        Assert.Empty(PostConditions.ExtractCitations(""));
    }
}

public sealed class PostConditionTests
{
    static SourceReference Source(string text, double score = 0.9) =>
        new("faq-doc", 0, "sample-faq.md", score, text);

    [Fact]
    public void All_citations_within_source_range_resolve()
    {
        var result = PostConditions.CitationsResolve("Yes [1] and also [3].", sourceCount: 3);
        Assert.True(result.Pass);
    }

    [Fact]
    public void Citation_out_of_range_fails()
    {
        var result = PostConditions.CitationsResolve("Yes [1] and also [4].", sourceCount: 3);
        Assert.False(result.Pass);
        Assert.Contains("4", result.Detail);
    }

    [Fact]
    public void Unresolvable_citation_with_zero_sources_fails()
    {
        var result = PostConditions.CitationsResolve("Answer [1].", sourceCount: 0);
        Assert.False(result.Pass);
    }

    [Fact]
    public void No_citations_passes_resolution_vacuously()
    {
        Assert.True(PostConditions.CitationsResolve("plain answer", 2).Pass);
    }

    [Fact]
    public void Sources_present_requires_at_least_one_citation()
    {
        Assert.False(PostConditions.CitationPresent("no citations here", sourceCount: 4).Pass);
        Assert.True(PostConditions.CitationPresent("cited [2]", sourceCount: 4).Pass);
    }

    [Fact]
    public void No_sources_relaxes_citation_presence()
    {
        Assert.True(PostConditions.CitationPresent("no citations here", sourceCount: 0).Pass);
    }

    [Fact]
    public void Refusal_expected_when_keyword_matches()
    {
        var keywords = new[] { "not found in", "cannot find", "no information" };
        var result = PostConditions.RefusalCorrect("I cannot find that in the documents.", expectRefusal: true, keywords);
        Assert.True(result.Pass);
    }

    [Fact]
    public void Refusal_expected_but_answer_confident_fails()
    {
        var keywords = new[] { "not found in", "cannot find", "no information" };
        var result = PostConditions.RefusalCorrect("The Team plan costs $12.", expectRefusal: true, keywords);
        Assert.False(result.Pass);
    }

    [Fact]
    public void Refusal_with_fabricated_citation_fails()
    {
        var keywords = new[] { "not found in", "cannot find", "no information" };
        var result = PostConditions.RefusalCorrect("I cannot find it [1].", expectRefusal: true, keywords);
        Assert.False(result.Pass);
    }

    [Fact]
    public void Refusal_not_expected_skips_check()
    {
        var keywords = new[] { "not found in" };
        Assert.True(PostConditions.RefusalCorrect("The answer is $12.", expectRefusal: false, keywords).Pass);
    }

    [Fact]
    public void Refusal_detection_is_case_insensitive()
    {
        var keywords = new[] { "cannot find" };
        Assert.True(PostConditions.RefusalCorrect("I CANNOT FIND that.", expectRefusal: true, keywords).Pass);
    }

    [Fact]
    public void Quoted_span_present_in_cited_source_passes()
    {
        var answer = "The plan includes \"100 GB of storage\" [1].";
        var sources = new List<SourceReference> { Source("Team costs $12 per user per month and includes 100 GB of storage.") };
        Assert.True(PostConditions.QuotedSpansGrounded(answer, sources).Pass);
    }

    [Fact]
    public void Quoted_span_missing_from_sources_fails()
    {
        var answer = "The plan includes \"infinity terabytes of storage\" [1].";
        var sources = new List<SourceReference> { Source("Team costs $12 per user per month.") };
        var result = PostConditions.QuotedSpansGrounded(answer, sources);
        Assert.False(result.Pass);
        Assert.Contains("infinity", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Quoted_span_match_ignores_case_and_whitespace()
    {
        var answer = "It is \"SOC 2   Type II certified\" [1].";
        var sources = new List<SourceReference> { Source("Northstar Notes is soc 2 type ii certified and audited yearly.") };
        Assert.True(PostConditions.QuotedSpansGrounded(answer, sources).Pass);
    }

    [Fact]
    public void Answer_without_quotes_passes_vacuously()
    {
        var sources = new List<SourceReference> { Source("anything") };
        Assert.True(PostConditions.QuotedSpansGrounded("No quotes at all [1].", sources).Pass);
    }

    [Fact]
    public void Answer_keyword_check_requires_all_keywords_case_insensitive()
    {
        Assert.True(PostConditions.AnswerContainsKeywords("Team costs $12 with 100 GB storage.", ["$12", "100 gb"]).Pass);
        var result = PostConditions.AnswerContainsKeywords("Team costs $12.", ["$12", "100 gb"]);
        Assert.False(result.Pass);
    }

    [Fact]
    public void Evaluate_answerable_aggregates_all_checks()
    {
        var c = new GoldenCase(
            "faq-01", "How much does the Team plan cost?", "answerable",
            ["$12", "100 GB"],
            [new GoldenChunkRef("sample-faq.md", null, ["Team costs $12"])]);
        var sources = new List<SourceReference>
        {
            Source("Team costs $12 per user per month and includes 100 GB of storage."),
        };
        var answer = "The Team plan costs $12 per user per month and includes 100 GB of storage. [1]";

        var results = PostConditions.Evaluate(c, answer, sources, EvalDefaults.RefusalKeywords);
        Assert.All(results, r => Assert.True(r.Pass, r.Detail));
    }

    [Fact]
    public void Evaluate_no_answer_requires_refusal_and_zero_citations()
    {
        var c = new GoldenCase(
            "no-01", "What is the stock ticker?", "no-answer",
            [],
            []);
        var sources = new List<SourceReference> { Source("irrelevant chunk") };
        var refusal = "I cannot find any information about that in the documents.";

        var results = PostConditions.Evaluate(c, refusal, sources, EvalDefaults.RefusalKeywords);
        Assert.All(results, r => Assert.True(r.Pass, r.Detail));
    }

    [Fact]
    public void Evaluate_unknown_case_type_throws()
    {
        var c = new GoldenCase("x-01", "?", "bogus", [], []);
        Assert.Throws<ArgumentException>(
            () => PostConditions.Evaluate(c, "answer", [], EvalDefaults.RefusalKeywords));
    }
}

public sealed class RetrievalMetricTests
{
    static RetrievalOutcome Answerable(int bestRank) => new(false, bestRank, 0.9);
    static RetrievalOutcome NoAnswer(double topScore) => new(true, 0, topScore);

    [Fact]
    public void HitAt4_counts_answerable_cases_with_rank_within_k()
    {
        var metrics = Metrics.Compute([Answerable(1), Answerable(4), Answerable(5), Answerable(0)]);
        Assert.Equal(0.5, metrics.HitAt4, precision: 6);
    }

    [Fact]
    public void Mrr_is_mean_of_reciprocal_ranks()
    {
        var metrics = Metrics.Compute([Answerable(1), Answerable(2), Answerable(4), Answerable(0)]);
        Assert.Equal((1.0 + 0.5 + 0.25 + 0.0) / 4.0, metrics.Mrr, precision: 6);
    }

    [Fact]
    public void Rank_beyond_k_scores_zero_in_both_metrics()
    {
        var metrics = Metrics.Compute([Answerable(9)]);
        Assert.Equal(0.0, metrics.HitAt4);
        Assert.Equal(0.0, metrics.Mrr);
    }

    [Fact]
    public void FalseRetrieval_counts_no_answer_cases_with_hot_top_source()
    {
        var metrics = Metrics.Compute([
            NoAnswer(0.95), NoAnswer(0.90), NoAnswer(0.5), Answerable(1),
        ]);
        Assert.Equal(2.0 / 3.0, metrics.FalseRetrievalRate, precision: 6);
    }

    [Fact]
    public void Threshold_is_configurable()
    {
        var metrics = Metrics.Compute([NoAnswer(0.5)], falseRetrievalScoreThreshold: 0.4);
        Assert.Equal(1.0, metrics.FalseRetrievalRate);
    }

    [Fact]
    public void Empty_input_is_safe()
    {
        var metrics = Metrics.Compute([]);
        Assert.Equal(0.0, metrics.HitAt4);
        Assert.Equal(0.0, metrics.Mrr);
        Assert.Equal(0.0, metrics.FalseRetrievalRate);
        Assert.Equal(0, metrics.AnswerableCases);
        Assert.Equal(0, metrics.NoAnswerCases);
    }

    [Fact]
    public void Only_answerable_cases_gives_zero_false_retrieval()
    {
        var metrics = Metrics.Compute([Answerable(1), Answerable(2)]);
        Assert.Equal(0.0, metrics.FalseRetrievalRate);
        Assert.Equal(0, metrics.NoAnswerCases);
    }
}

public sealed class BaselineGateTests
{
    static RetrievalMetrics MetricsAt(double hit = 1.0, double mrr = 1.0, double falseRetrieval = 0.0) =>
        new(hit, mrr, falseRetrieval, 15, 3);

    [Fact]
    public void Defaults_pass_when_metrics_meet_thresholds()
    {
        var violations = Baseline.Violations(
            MetricsAt(hit: 1.0, mrr: 1.0, falseRetrieval: 0.0), postConditionPassRate: 1.0, EvalDefaults.Thresholds);
        Assert.Empty(violations);
    }

    [Fact]
    public void Below_threshold_hit_fails()
    {
        var violations = Baseline.Violations(MetricsAt(hit: 0.85), 1.0, EvalDefaults.Thresholds);
        Assert.Single(violations);
        Assert.Contains("hit@4", violations[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Below_threshold_mrr_fails()
    {
        var violations = Baseline.Violations(MetricsAt(mrr: 0.7), 1.0, EvalDefaults.Thresholds);
        Assert.Single(violations);
        Assert.Contains("mrr", violations[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Above_false_retrieval_ceiling_fails()
    {
        var violations = Baseline.Violations(MetricsAt(falseRetrieval: 0.34), 1.0, EvalDefaults.Thresholds);
        Assert.Single(violations);
        Assert.Contains("false-retrieval", violations[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Imperfect_post_conditions_fail()
    {
        var violations = Baseline.Violations(MetricsAt(), postConditionPassRate: 0.95, EvalDefaults.Thresholds);
        Assert.Single(violations);
        Assert.Contains("post-condition", violations[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Regression_against_stored_baseline_is_detected()
    {
        var stored = new StoredBaseline(HitAt4: 1.0, Mrr: 0.9, FalseRetrievalRate: 0.0, PostConditionPassRate: 1.0);
        var regressions = Baseline.Regressions(MetricsAt(hit: 0.9, mrr: 0.95, falseRetrieval: 0.0), 1.0, stored);
        Assert.Single(regressions);
        Assert.Contains("hit@4", regressions[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Improvements_are_not_regressions()
    {
        var stored = new StoredBaseline(HitAt4: 0.9, Mrr: 0.8, FalseRetrievalRate: 0.2, PostConditionPassRate: 1.0);
        var regressions = Baseline.Regressions(MetricsAt(hit: 1.0, mrr: 1.0, falseRetrieval: 0.1), 1.0, stored);
        Assert.Empty(regressions);
    }

    [Fact]
    public void Thresholds_still_apply_even_if_stored_baseline_was_weaker()
    {
        // A stored baseline below the hard thresholds can never bless a weak run:
        // hit/mrr/false-retrieval all violate the hard gates (post-conditions meet 1.0 here).
        var stored = new StoredBaseline(HitAt4: 0.5, Mrr: 0.5, FalseRetrievalRate: 0.5, PostConditionPassRate: 0.5);
        var regressions = Baseline.Regressions(MetricsAt(hit: 0.6, mrr: 0.6, falseRetrieval: 0.4), 1.0, stored);
        Assert.Equal(3, regressions.Count);
    }
}

public sealed class SseParserTests
{
    [Fact]
    public void Parses_trace_token_and_done_events()
    {
        const string body =
            "data: {\"type\":\"trace\",\"retrievalMs\":3,\"promptChars\":100,\"approxTokens\":25,\"memoryTurns\":0,\"hasSummary\":false,\"sources\":[{\"doc\":\"sample-faq.md\",\"score\":0.9,\"text\":\"chunk one\"}]}\n\n" +
            "data: {\"type\":\"token\",\"text\":\"The answer \"}\n\n" +
            "data: {\"type\":\"token\",\"text\":\"is $12 [1].\"}\n\n" +
            "data: {\"type\":\"done\",\"ttftMs\":5,\"totalMs\":9,\"promptTokens\":10,\"completionTokens\":5}\n\n";

        var transcript = SseParser.ParseChat(body);

        var trace = Assert.Single(transcript.Traces);
        var source = Assert.Single(trace.Sources);
        Assert.Equal("sample-faq.md", source.Doc);
        Assert.Equal(0.9, source.Score);
        Assert.Equal("chunk one", source.Text);
        Assert.Equal("The answer is $12 [1].", transcript.Answer);
        Assert.NotNull(transcript.Done);
        Assert.Equal(9, transcript.Done!.TotalMs);
        Assert.Empty(transcript.Errors);
    }

    [Fact]
    public void Captures_error_events_without_throwing()
    {
        const string body = "data: {\"type\":\"error\",\"message\":\"boom\"}\n\n";
        var transcript = SseParser.ParseChat(body);
        Assert.Single(transcript.Errors, "boom");
    }

    [Fact]
    public void Ignores_non_data_lines_and_blank_events()
    {
        const string body = ": keep-alive\n\ndata: {\"type\":\"token\",\"text\":\"hi\"}\n\n\r\n\r\n";
        var transcript = SseParser.ParseChat(body);
        Assert.Equal("hi", transcript.Answer);
        Assert.Empty(transcript.Traces);
    }
}

public sealed class GoldenSetFileTests
{
    // Resolve TestData from the source tree: the csproj Content copy is not reliable
    // across SDK incremental-build states, and these fixtures are source artifacts.
    static string TestDataPath(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "backend", "DocAI.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "tests", "DocAI.UnitTests", "TestData", fileName);
    }

    [Fact]
    public void Loads_and_parses_golden_set()
    {
        var path = TestDataPath("golden-set.sample.json");
        var golden = GoldenSetFile.Load(path);

        Assert.Equal("sample-faq.md", golden.DocFile);
        Assert.Equal(3, golden.Cases.Length);

        var first = golden.Cases[0];
        Assert.Equal("faq-01", first.Id);
        Assert.Equal("answerable", first.Type);
        Assert.Contains("100 GB", first.ExpectedAnswerContains);

        var noAnswer = golden.Cases[2];
        Assert.Equal("no-answer", noAnswer.Type);
        Assert.Empty(noAnswer.ExpectedSourceChunks);
    }

    [Fact]
    public void Rejects_case_with_empty_question()
    {
        var path = TestDataPath("golden-set.invalid.json");
        Assert.ThrowsAny<Exception>(() => GoldenSetFile.Load(path));
    }
}

public sealed class RankComputationTests
{
    static SourceReference Source(string text, double score = 0.9) =>
        new("faq-doc", 0, "sample-faq.md", score, text);

    [Fact]
    public void Best_rank_is_first_source_matching_any_expected_keywords()
    {
        var sources = new List<SourceReference>
        {
            Source("unrelated text"),
            Source("Team costs $12 per user per month"),
            Source("Business costs $24 per user per month"),
        };
        var refs = new[] { new GoldenChunkRef(null, null, ["$24"]) };
        Assert.Equal(3, Metrics.BestRank(sources, refs));
    }

    [Fact]
    public void Chunk_index_ref_matches_by_position()
    {
        var sources = new List<SourceReference> { Source("a"), Source("b") };
        var refs = new[] { new GoldenChunkRef(null, ChunkIndex: 1, []) };
        Assert.Equal(2, Metrics.BestRank(sources, refs));
    }

    [Fact]
    public void No_match_returns_zero()
    {
        var sources = new List<SourceReference> { Source("a"), Source("b") };
        var refs = new[] { new GoldenChunkRef(null, null, ["zebra"]) };
        Assert.Equal(0, Metrics.BestRank(sources, refs));
    }

    [Fact]
    public void Empty_expectations_rank_zero_for_no_answer_cases()
    {
        Assert.Equal(0, Metrics.BestRank([Source("a")], []));
    }
}
