using System.Text;
using System.Text.Json;
using DocAI.Guardrails;
using DocAI.Llm;

namespace DocAI.Orchestration;

/// <summary>One completed step's output, as fed to the consolidation prompt.</summary>
public sealed record StepOutput(string StepId, string Role, string Output);

/// <summary>A source offered to the report LLM as citation [n], carrying the chunk index for references.</summary>
public sealed record SourceRef(int Number, string DocId, string DocName, int ChunkIndex, string Text)
{
    public SourceChunk ToSourceChunk() => new(Number, DocId, DocName, Text);
}

/// <summary>One entry of the persisted references: which claims cited source [n].</summary>
public sealed record DeliverableSourceEntry(int N, string DocId, string DocName, int ChunkIndex, IReadOnlyList<int> CitedBy);

/// <summary>Verification summary counts embedded in the persisted references json.</summary>
public sealed record DeliverableVerificationSummary(int Total, int Verified, int Unverified, int Conflicting);

public sealed record DeliverableReferences(
    IReadOnlyList<DeliverableSourceEntry> Sources,
    DeliverableVerificationSummary Verification);

/// <summary>The built deliverable content, ready for persistence.</summary>
public sealed record DeliverableContent(
    string Title,
    string Format,
    string ContentMd,
    string ReferencesJson,
    VerificationReport Verification);

/// <summary>
/// Pure consolidation core (T-20): asks the chat client for a consolidated markdown
/// report over the step outputs and the numbered sources pool, then keeps every claim
/// but labels it deterministically — Verified claims are left untouched, Unverified
/// claims get a "(unverified)" annotation and Conflicting claims get "(conflicting)"
/// plus both quoted source texts — and appends a verification legend. No blocking:
/// unverified claims stay in the report.
/// </summary>
public static class DeliverableBuilder
{
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string SystemPrompt =>
        """
        You are a report consolidator. Combine the step outputs below into one cohesive markdown report.
        Structure the report for scanning: start with a one-paragraph summary, then use ## section headings,
        short paragraphs (two to four sentences), and bullet lists for parallel facts. Never emit a paragraph
        longer than five sentences.
        Every factual claim must end with a citation marker [n] where n is a source number from the SOURCES list.
        When a claim states a fact, quote the exact supporting text from that source in double quotes.
        Cite only sources from the SOURCES list; never invent sources or citation numbers.
        """;

    public static async Task<DeliverableContent> BuildAsync(
        string goal,
        string title,
        string format,
        IReadOnlyList<StepOutput> stepOutputs,
        IReadOnlyList<SourceRef> sources,
        IChatClient chatClient,
        CancellationToken cancellationToken = default)
    {
        var messages = new List<ChatMessage>
        {
            new("system", SystemPrompt),
            new("user", UserPrompt(goal, stepOutputs, sources)),
        };

        var completion = await chatClient.CompleteAsync(messages, tools: null, jsonMode: false, cancellationToken);
        return Render(title, format, completion.Content, sources);
    }

    public static DeliverableContent Render(
        string title,
        string format,
        string reportText,
        IReadOnlyList<SourceRef> sources)
    {
        var claims = CitationParser.Parse(reportText);
        var verification = new CitationVerifier().Verify(claims, [.. sources.Select(s => s.ToSourceChunk())]);

        var content = $"""
            # {title}

            {Annotate(reportText, claims)}

            {Legend(verification)}
            """;

        var references = new DeliverableReferences(BuildSourceEntries(claims, sources), new DeliverableVerificationSummary(
            Total: verification.TotalCount,
            Verified: verification.VerifiedCount,
            Unverified: verification.UnverifiedCount,
            Conflicting: verification.ConflictingCount));

        return new DeliverableContent(
            Title: title,
            Format: format,
            ContentMd: content,
            ReferencesJson: JsonSerializer.Serialize(references, JsonOptions),
            Verification: verification);
    }

    static string UserPrompt(string goal, IReadOnlyList<StepOutput> stepOutputs, IReadOnlyList<SourceRef> sources)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Goal: {goal}");
        builder.AppendLine();
        builder.AppendLine("STEP OUTPUTS:");
        foreach (var output in stepOutputs)
            builder.AppendLine($"- [{output.StepId} / {output.Role}]: {output.Output}");
        builder.AppendLine();
        builder.AppendLine("SOURCES:");
        foreach (var source in sources)
            builder.AppendLine($"[{source.Number}] {source.DocName} (chunk {source.ChunkIndex}): {source.Text}");
        builder.AppendLine();
        builder.AppendLine("Write the consolidated markdown report now, citing only the numbered sources above.");
        return builder.ToString();
    }

    static string Annotate(string reportText, IReadOnlyList<Claim> claims)
    {
        var builder = new StringBuilder();
        var cursor = 0;
        foreach (var claim in claims)
        {
            var index = reportText.IndexOf(claim.Text, cursor, StringComparison.Ordinal);
            if (index < 0)
            {
                // Should not happen (claims are substrings of the text in order); keep the original.
                continue;
            }

            builder.Append(reportText[cursor..index]);
            builder.Append(claim.Text);
            builder.Append(Annotation(claim));
            cursor = index + claim.Text.Length;
        }

        builder.Append(reportText[cursor..]);
        return builder.ToString();
    }

    static string Annotation(Claim claim) => claim.Label switch
    {
        TrustLabel.Verified => "",
        TrustLabel.Conflicting => " *(conflicting)*" + QuoteEvidence(claim),
        _ => " *(unverified)*",
    };

    static string QuoteEvidence(Claim claim)
    {
        var builder = new StringBuilder();
        foreach (var evidence in claim.Evidence)
            builder.Append($"\n\n- [{evidence.SourceNumber}] {evidence.DocName}: \"{evidence.SourceText}\"");
        return builder.ToString();
    }

    static string Legend(VerificationReport report) =>
        $"""
        ## Verification legend

        ✓ verified: {report.VerifiedCount} · ○ unverified: {report.UnverifiedCount} · ⚡ conflicting: {report.ConflictingCount}
        """;

    static IReadOnlyList<DeliverableSourceEntry> BuildSourceEntries(IReadOnlyList<Claim> claims, IReadOnlyList<SourceRef> sources) =>
        [.. sources.Select(source => new DeliverableSourceEntry(
            N: source.Number,
            DocId: source.DocId,
            DocName: source.DocName,
            ChunkIndex: source.ChunkIndex,
            CitedBy: [.. claims
                .Select((claim, index) => (Claim: claim, Number: index + 1))
                .Where(pair => pair.Claim.Citations.Contains(source.Number))
                .Select(pair => pair.Number)]))];
}
