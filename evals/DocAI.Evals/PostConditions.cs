using System.Text.RegularExpressions;
using DocAI.Rag;

namespace DocAI.Evals;

/// <summary>Deterministic post-conditions over one chat transcript. Pure functions — no I/O, no LLM.</summary>
public static partial class PostConditions
{
    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex CitationRegex();

    [GeneratedRegex("([\"“”])([^“”\"]{2,})\\1")]
    private static partial Regex QuotedSpanRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    /// <summary>Distinct [n] citations in order of first appearance. Bracketed non-numbers are ignored.</summary>
    public static IReadOnlyList<int> ExtractCitations(string answer)
    {
        var seen = new List<int>();
        foreach (Match match in CitationRegex().Matches(answer))
        {
            var n = int.Parse(match.Groups[1].Value);
            if (!seen.Contains(n)) seen.Add(n);
        }

        return seen;
    }

    /// <summary>(a) every citation [n] resolves to a chunk in the trace's sources (1-based).</summary>
    public static CheckResult CitationsResolve(string answer, int sourceCount)
    {
        var citations = ExtractCitations(answer);
        var outOfRange = citations.Where(n => n < 1 || n > sourceCount).ToList();
        return outOfRange.Count == 0
            ? CheckResult.Ok()
            : CheckResult.Fail($"citation(s) [{string.Join("], [", outOfRange)}] do not resolve to {sourceCount} trace source(s)");
    }

    /// <summary>(b) at least one citation when sources exist; vacuous pass when none were retrieved.</summary>
    public static CheckResult CitationPresent(string answer, int sourceCount)
    {
        if (sourceCount <= 0) return CheckResult.Ok();
        return ExtractCitations(answer).Count > 0
            ? CheckResult.Ok()
            : CheckResult.Fail($"no citation in answer despite {sourceCount} retrieved source(s)");
    }

    /// <summary>
    /// (c) no-answer questions produce refusal-pattern answers AND zero fabricated citations.
    /// Not enforced for answerable cases.
    /// </summary>
    public static CheckResult RefusalCorrect(string answer, bool expectRefusal, IReadOnlyList<string> refusalKeywords)
    {
        if (!expectRefusal) return CheckResult.Ok();

        var citations = ExtractCitations(answer);
        if (citations.Count > 0)
            return CheckResult.Fail($"refusal answer must not contain fabricated citations, found [{string.Join("], [", citations)}]");

        var matched = refusalKeywords.FirstOrDefault(keyword =>
            answer.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        return matched is not null
            ? CheckResult.Ok()
            : CheckResult.Fail($"no refusal pattern found (looked for: {string.Join(", ", refusalKeywords)})");
    }

    /// <summary>(d) every quoted span in the answer appears (normalized substring) in a cited chunk's text.
    /// Falls back to all trace sources when citations do not resolve (check (a) flags that separately).</summary>
    public static CheckResult QuotedSpansGrounded(string answer, IReadOnlyList<SourceReference> sources)
    {
        var matches = QuotedSpanRegex().Matches(answer);
        if (matches.Count == 0) return CheckResult.Ok();
        if (sources.Count == 0) return CheckResult.Fail("answer quotes spans but no trace sources exist");

        // Prefer cited chunks; fall back to the full trace pool when citations don't resolve
        // (check (a) flags the unresolved citation separately).
        var citations = ExtractCitations(answer);
        var cited = citations
            .Where(index => index >= 1 && index <= sources.Count)
            .Select(index => sources[index - 1].Text)
            .Select(Normalize)
            .ToList();
        var pool = cited.Count > 0
            ? cited
            : sources.Select(source => Normalize(source.Text)).ToList();

        foreach (Match match in matches)
        {
            var span = Normalize(match.Groups[2].Value);
            if (span.Length == 0) continue;
            if (!pool.Any(text => text.Contains(span, StringComparison.Ordinal)))
                return CheckResult.Fail($"quoted span \"{match.Groups[2].Value}\" not found in cited chunk text");
        }

        return CheckResult.Ok();
    }

    /// <summary>All expected answer keywords appear in the answer (normalized, case-insensitive).</summary>
    public static CheckResult AnswerContainsKeywords(string answer, IReadOnlyList<string> keywords)
    {
        var normalized = Normalize(answer);
        var missing = keywords.Where(keyword => !normalized.Contains(Normalize(keyword), StringComparison.Ordinal)).ToList();
        return missing.Count == 0
            ? CheckResult.Ok()
            : CheckResult.Fail($"answer missing keyword(s): {string.Join(", ", missing)}");
    }

    /// <summary>Runs the deterministic checks for one golden case. Throws on unknown case type.</summary>
    public static IReadOnlyList<CheckResult> Evaluate(
        GoldenCase goldenCase,
        string answer,
        IReadOnlyList<SourceReference> sources,
        IReadOnlyList<string> refusalKeywords)
    {
        switch (goldenCase.Type)
        {
            case "answerable":
                var checks = new List<CheckResult>
                {
                    CitationsResolve(answer, sources.Count),
                    CitationPresent(answer, sources.Count),
                    QuotedSpansGrounded(answer, sources),
                };
                if (goldenCase.ExpectedAnswerContains.Length > 0)
                    checks.Add(AnswerContainsKeywords(answer, goldenCase.ExpectedAnswerContains));
                return checks;

            case "no-answer":
                return [RefusalCorrect(answer, expectRefusal: true, refusalKeywords)];

            default:
                throw new ArgumentException($"unknown golden case type '{goldenCase.Type}'", nameof(goldenCase));
        }
    }

    /// <summary>Normalization for substring matching: lowercase, whitespace collapsed, quotes stripped.</summary>
    public static string Normalize(string text) =>
        WhitespaceRegex().Replace(text.ToLowerInvariant(), " ").Trim().Replace("\"", "").Replace("“", "").Replace("”", "");
}
