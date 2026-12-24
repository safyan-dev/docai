namespace DocAI.Rag;

public sealed class RulesIntentClassifier : IIntentClassifier
{
    static readonly string[] ReportPhrases =
    [
        "compare",
        "report",
        "synthesiz",
        "analyze difference",
        "analyse difference",
        "write a summary",
        "summarize all",
        "summarise all",
    ];

    public ChatIntent Classify(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return ChatIntent.QuickAsk;

        var normalized = message.Trim().ToLowerInvariant();
        foreach (var phrase in ReportPhrases)
        {
            if (normalized.Contains(phrase, StringComparison.Ordinal)) return ChatIntent.Report;
        }

        return ChatIntent.QuickAsk;
    }
}