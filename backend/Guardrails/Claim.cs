namespace RagLab.Guardrails;

/// <summary>Trust label assigned to a claim by citation verification.</summary>
public enum TrustLabel
{
    Verified,
    Unverified,
    Conflicting,
}

/// <summary>A source chunk reference backing (or contradicting) a claim, with the source text so conflicting evidence can quote both sides.</summary>
public sealed record EvidenceRef(int SourceNumber, string DocId, string DocName, string SourceText);

/// <summary>
/// A single claim extracted from agent/report text, plus its citations and the
/// verification verdict. Label starts at <see cref="TrustLabel.Unverified"/> (conservative
/// default) and is set by <see cref="CitationVerifier.Verify(IReadOnlyList{Claim}, IReadOnlyList{SourceChunk})"/>.
/// </summary>
public sealed class Claim
{
    public Claim(string text, IReadOnlyList<int> citations)
    {
        Text = text;
        Citations = citations;
    }

    /// <summary>The claim text as it appeared in the agent/report output, citation markers included.</summary>
    public string Text { get; }

    /// <summary>Distinct citation numbers in order of first appearance, e.g. [1] and [2] -> [1, 2].</summary>
    public IReadOnlyList<int> Citations { get; }

    /// <summary>Source chunks that back the claim (Verified) or that were captured as conflicting evidence (Conflicting).</summary>
    public IReadOnlyList<EvidenceRef> Evidence { get; set; } = [];

    public TrustLabel Label { get; set; } = TrustLabel.Unverified;

    /// <summary>Why the label was assigned (e.g. "no citation", "citation does not resolve", "no checkable span").</summary>
    public string Reason { get; set; } = "";

    /// <summary>True when the claim cannot ever count as Verified (no citations, or unresolved citations only).</summary>
    public bool IsBlocked { get; set; }

    /// <summary>Machine-readable flags, e.g. "no-citation", "dangling-citation".</summary>
    public IReadOnlyList<string> Flags { get; set; } = [];
}

/// <summary>One entry of the citation pool available to the step that produced the text: the (number, docId, docName, text) tuple the prompt presented as [n].</summary>
public sealed record SourceChunk(int Number, string DocId, string DocName, string Text);
