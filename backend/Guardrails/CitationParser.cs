using System.Text.RegularExpressions;

namespace RagLab.Guardrails;

/// <summary>
/// Deterministic parser that splits agent/report text into claims and extracts [n] citations.
///
/// Segmentation rules (kept deliberately simple, MVP):
///   - A claim ends at '.', '!' or '?' when followed by whitespace or end of text, or at a line break.
///   - No special handling for abbreviations ("e.g.") or decimal numbers ("1.5") — they split a claim.
///   - Everything between two boundaries is one claim, trimmed; empty segments are dropped.
///   - Citations are the distinct [n] numbers in a claim, in order of first appearance; they stay in the text too.
///   - A claim with no [n] markers yields an empty Citations list so the verifier can block it later.
/// </summary>
public static partial class CitationParser
{
    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex CitationRegex();

    public static IReadOnlyList<Claim> Parse(string text)
    {
        List<Claim> claims = [];
        foreach (var segment in SplitSegments(text))
        {
            var trimmed = segment.Trim();
            if (trimmed.Length == 0)
                continue;

            var citations = CitationRegex().Matches(trimmed)
                .Select(m => int.Parse(m.Groups[1].Value))
                .Distinct()
                .ToList();

            claims.Add(new Claim(trimmed, citations));
        }

        return claims;
    }

    static IEnumerable<string> SplitSegments(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var isBoundary = c is '\n' or '\r' ||
                (c is '.' or '!' or '?' &&
                 (i == text.Length - 1 || char.IsWhiteSpace(text[i + 1])));
            if (isBoundary)
            {
                yield return text[start..(i + 1)];
                start = i + 1;
            }
        }

        if (start < text.Length)
            yield return text[start..];
    }
}
