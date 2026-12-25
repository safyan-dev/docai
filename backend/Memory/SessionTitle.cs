using System.Text.RegularExpressions;

namespace DocAI.Memory;

/// <summary>
/// Rule-based chat naming (no LLM call): derives the sidebar title from the first
/// user prompt. Report-intent prompts get a "Report —" prefix; everything else is
/// the prompt's first line cut at a word boundary. Q-01 stays deterministic.
/// </summary>
public static partial class SessionTitle
{
    const int MaxLength = 48;

    [GeneratedRegex(@"\b(report|compare|synthes\w*|analy[sz]e|differences? between)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ReportIntent();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static string FromPrompt(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return "";

        var raw = Whitespace().Replace(prompt.Trim(), " ");
        var truncated = raw.Length > MaxLength;
        var text = truncated ? raw[..MaxLength] : raw;

        if (ReportIntent().IsMatch(raw) && !text.StartsWith("Report — ", StringComparison.OrdinalIgnoreCase))
            text = "Report — " + text;

        if (truncated && text.Contains(' '))
            text = text[..text.LastIndexOf(' ')];

        return text.TrimEnd() + (truncated ? "…" : "");
    }
}
