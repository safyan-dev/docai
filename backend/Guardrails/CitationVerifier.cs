using System.Text.RegularExpressions;

namespace RagLab.Guardrails;

/// <summary>
/// Aggregated result of citation verification: the labeled claims plus counts per label.
/// </summary>
public sealed record VerificationReport(IReadOnlyList<Claim> Claims)
{
    public int VerifiedCount => Claims.Count(c => c.Label == TrustLabel.Verified);
    public int UnverifiedCount => Claims.Count(c => c.Label == TrustLabel.Unverified);
    public int ConflictingCount => Claims.Count(c => c.Label == TrustLabel.Conflicting);
    public int BlockedCount => Claims.Count(c => c.IsBlocked);
    public int TotalCount => Claims.Count;
}

/// <summary>
/// Deterministic citation verifier (FR-06 trust layer). Produces Verified / Unverified / Conflicting
/// labels for parsed claims against the source chunks that were actually available to the step.
/// Purely rule-based: no IChatClient, no embeddings, no I/O.
///
/// Matching rules (deterministic, documented, conservative — a wrong Verified is worse than none):
///   - Checkable spans are double-quoted spans in the claim text (straight " or curly “ ” pairs).
///   - Texts and spans are normalized (lowercase, whitespace collapsed) before comparison.
///   - Short spans (&lt; 20 chars, e.g. numbers/prices) must appear verbatim (normalized) in the cited text —
///     no fuzzy matching, so "$4,900" can never match "$5,900".
///   - Long spans (>= 20 chars) also match when similarity >= 0.85 (Levenshtein ratio), tolerating
///     minor transcription differences.
/// Verdict rules per claim:
///   - No citations at all -> Unverified, reason "no citation", blocked (never Verified, even if the
///     claim text matches a source verbatim).
///   - Any citation that does not resolve to a source in the pool -> Unverified, reason
///     "citation does not resolve", flagged "dangling-citation", blocked.
///   - Citations resolve but no quoted span -> Unverified, reason "no checkable span" (conservative).
///   - Quoted span: every cited source contains it -> Verified; 2+ sources is "corroborated".
///     Some cited sources contain it, others don't -> Conflicting, evidence captures BOTH source texts.
///     No cited source contains it -> Unverified, reason "quoted span not found in cited source".
/// </summary>
public sealed partial class CitationVerifier
{
    const int FuzzyMinSpanLength = 20;
    const double FuzzyThreshold = 0.85;

    [GeneratedRegex("[\"“](.+?)[\"”]")]
    private static partial Regex QuotedSpanRegex();

    public VerificationReport Verify(IReadOnlyList<Claim> claims, IReadOnlyList<SourceChunk> sources)
    {
        var pool = sources.ToDictionary(s => s.Number);

        foreach (var claim in claims)
        {
            VerifyClaim(claim, pool);
        }

        return new VerificationReport(claims);
    }

    static void VerifyClaim(Claim claim, Dictionary<int, SourceChunk> pool)
    {
        if (claim.Citations.Count == 0)
        {
            claim.Label = TrustLabel.Unverified;
            claim.Reason = "no citation";
            claim.IsBlocked = true;
            claim.Flags = ["no-citation"];
            return;
        }

        var resolved = claim.Citations.Where(n => pool.ContainsKey(n)).ToList();
        var dangling = claim.Citations.Where(n => !pool.ContainsKey(n)).ToList();

        if (dangling.Count > 0)
        {
            claim.Label = TrustLabel.Unverified;
            claim.Reason = "citation does not resolve";
            claim.IsBlocked = true;
            claim.Flags = ["dangling-citation"];
            return;
        }

        var spans = ExtractQuotedSpans(claim.Text);
        if (spans.Count == 0)
        {
            claim.Label = TrustLabel.Unverified;
            claim.Reason = "no checkable span";
            return;
        }

        var citedSources = resolved.Select(n => pool[n]).ToList();
        var matching = citedSources.Where(s => MatchesAnySpan(spans, s.Text)).ToList();
        var evidence = citedSources
            .Select(s => new EvidenceRef(s.Number, s.DocId, s.DocName, s.Text))
            .ToList();
        claim.Evidence = evidence;

        if (matching.Count == citedSources.Count)
        {
            claim.Label = TrustLabel.Verified;
            claim.Reason = citedSources.Count > 1
                ? $"quoted span corroborated by {citedSources.Count} cited sources"
                : "quoted span matches cited source";
        }
        else if (matching.Count > 0)
        {
            claim.Label = TrustLabel.Conflicting;
            claim.Reason = "cited sources disagree on quoted span";
        }
        else
        {
            claim.Label = TrustLabel.Unverified;
            claim.Reason = "quoted span not found in cited source";
        }
    }

    static List<string> ExtractQuotedSpans(string text) =>
        QuotedSpanRegex().Matches(text)
            .Select(m => m.Groups[1].Value)
            .Where(g => g.Trim().Length > 0)
            .ToList();

    static bool MatchesAnySpan(List<string> spans, string sourceText)
    {
        var normalizedSource = Normalize(sourceText);
        return spans.Any(span => Matches(span, normalizedSource));
    }

    static bool Matches(string span, string normalizedSource)
    {
        var normalizedSpan = Normalize(span);
        if (normalizedSource.Contains(normalizedSpan, StringComparison.Ordinal))
            return true;

        // Fuzzy matching only for long spans: short numeric spans like "$4,900" must never
        // fuzzy-match a different number such as "$5,900".
        return normalizedSpan.Length >= FuzzyMinSpanLength &&
               FuzzyContains(normalizedSpan, normalizedSource);
    }

    /// <summary>Slides a window of the span's length over the source and reports whether any window is similar enough. Tolerates a few differing characters/words in the middle of a long quoted span.</summary>
    static bool FuzzyContains(string span, string source)
    {
        if (span.Length > source.Length)
            return false;

        for (var i = 0; i + span.Length <= source.Length; i++)
        {
            if (Similarity(span, source.Substring(i, span.Length)) >= FuzzyThreshold)
                return true;
        }

        return false;
    }

    static string Normalize(string s) =>
        Regex.Replace(s.Trim().ToLowerInvariant(), @"\s+", " ");

    /// <summary>Levenshtein-based similarity ratio in [0, 1] (1 = identical).</summary>
    static double Similarity(string a, string b)
    {
        var distance = Levenshtein(a, b);
        var max = Math.Max(a.Length, b.Length);
        return max == 0 ? 1 : 1 - (double)distance / max;
    }

    static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var previous = new int[a.Length + 1];
        var current = new int[a.Length + 1];
        for (var i = 0; i <= a.Length; i++)
            previous[i] = i;

        for (var j = 1; j <= b.Length; j++)
        {
            current[0] = j;
            for (var i = 1; i <= a.Length; i++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[i] = Math.Min(Math.Min(current[i - 1] + 1, previous[i] + 1), previous[i - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[a.Length];
    }
}
