using System.Reflection;
using RagLab.Guardrails;
using RagLab.Llm;

namespace RagLab.UnitTests;

public class CitationVerifierTests
{
    static SourceChunk Src(int number, string docId, string docName, string text) =>
        new(number, docId, docName, text);

    static IReadOnlyList<SourceChunk> Sources(params SourceChunk[] chunks) => chunks;

    // --- AC: claim citing [1] where source 1 contains the quoted span -> Verified ---

    [Fact]
    public void CitedSpanFoundInSource_IsVerified()
    {
        var claims = CitationParser.Parse("Rent is \"$4,900/month\" per the lease [1].");
        var sources = Sources(Src(1, "doc-1", "lease.pdf", "The monthly rent is $4,900/month as agreed in section 2."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Verified, claim.Label);
        Assert.Equal([1], claim.Citations);
        Assert.NotEmpty(claim.Evidence);
        Assert.Equal("lease.pdf", claim.Evidence[0].DocName);
    }

    // --- AC: claim citing [1] where source 1 does NOT contain the span -> Unverified, never Verified ---

    [Fact]
    public void CitedSpanNotInSource_IsUnverified_NeverVerified()
    {
        var claims = CitationParser.Parse("Rent is \"$2,000/month\" per the lease [1].");
        var sources = Sources(Src(1, "doc-1", "lease.pdf", "The monthly rent is $4,900/month as agreed in section 2."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Unverified, claim.Label);
        Assert.NotEqual(TrustLabel.Verified, claim.Label);
        Assert.NotEmpty(claim.Reason);
    }

    // --- AC: claim with citations but nothing checkable -> Unverified "no checkable span" ---

    [Fact]
    public void ClaimWithNoQuotedSpan_IsUnverified_NoCheckableSpan()
    {
        var claims = CitationParser.Parse("The lease was signed last year [1].");
        var sources = Sources(Src(1, "doc-1", "lease.pdf", "The lease was signed in 2024."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Unverified, claim.Label);
        Assert.Equal("no checkable span", claim.Reason);
    }

    // --- AC: dangling citation [5] with only 2 sources -> Unverified + flagged ---

    [Fact]
    public void DanglingCitation_IsUnverified_AndFlagged()
    {
        var claims = CitationParser.Parse("Rent is \"$4,900/month\" per the lease [5].");
        var sources = Sources(
            Src(1, "doc-1", "lease.pdf", "The monthly rent is $4,900/month as agreed."),
            Src(2, "doc-2", "policy.pdf", "Parking is $150/month."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Unverified, claim.Label);
        Assert.Equal("citation does not resolve", claim.Reason);
        Assert.Contains("dangling-citation", claim.Flags);
    }

    // --- AC: no-citation claim -> Unverified + blocked, even if its text matches a source ---

    [Fact]
    public void NoCitationClaim_IsUnverified_AndBlocked_EvenWhenTextMatchesSource()
    {
        var claims = CitationParser.Parse("The monthly rent is $4,900/month as agreed in section 2.");
        var sources = Sources(Src(1, "doc-1", "lease.pdf", "The monthly rent is $4,900/month as agreed in section 2."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Unverified, claim.Label);
        Assert.Equal("no citation", claim.Reason);
        Assert.True(claim.IsBlocked);
        Assert.NotEqual(TrustLabel.Verified, claim.Label);
    }

    // --- AC: conflicting numbers across two cited sources -> Conflicting with both texts captured ---

    [Fact]
    public void CitedSourcesDisagreeOnQuotedNumber_IsConflicting_WithBothSourceTexts()
    {
        var claims = CitationParser.Parse("The rent is \"$4,900\" per the lease [1] [2].");
        var sources = Sources(
            Src(1, "doc-1", "lease.pdf", "The monthly rent is $4,900/month according to the signed agreement."),
            Src(2, "doc-2", "quote.pdf", "The updated quote says the monthly rent is $5,900/month."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Conflicting, claim.Label);

        var texts = claim.Evidence.Select(e => e.SourceText).ToList();
        Assert.Contains(sources[0].Text, texts);
        Assert.Contains(sources[1].Text, texts);
    }

    // --- AC: two sources agreeing on the same span -> Verified (corroborated) ---

    [Fact]
    public void TwoSourcesAgreeing_IsVerified_Corroborated()
    {
        var claims = CitationParser.Parse("Rent is \"$4,900/month\" per the lease [1] [2].");
        var sources = Sources(
            Src(1, "doc-1", "lease.pdf", "The monthly rent is $4,900/month as agreed in section 2."),
            Src(2, "doc-2", "summary.pdf", "Summary: monthly rent is $4,900/month for unit 3B."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Verified, claim.Label);
        Assert.Equal(2, claim.Evidence.Count);
        Assert.Contains("corroborat", claim.Reason);
    }

    // --- AC: report aggregates correct counts ---

    [Fact]
    public void Report_AggregatesCountsPerLabel()
    {
        var text =
            "Rent is \"$4,900/month\" per the lease [1]. " +          // Verified
            "The lease was signed last year. " +                       // Unverified (no citation, blocked)
            "Parking adds \"$250/month\" per the quote [1] [2].";      // Conflicting (only source 2 says $250)

        var claims = CitationParser.Parse(text);
        var sources = Sources(
            Src(1, "doc-1", "lease.pdf", "The monthly rent is $4,900/month as agreed in section 2."),
            Src(2, "doc-2", "quote.pdf", "The updated quote says parking is $250/month."));

        var report = new CitationVerifier().Verify(claims, sources);

        Assert.Equal(3, report.Claims.Count);
        Assert.Equal(1, report.VerifiedCount);
        Assert.Equal(1, report.UnverifiedCount);
        Assert.Equal(1, report.ConflictingCount);
        Assert.Equal(3, report.TotalCount);
        Assert.Equal(1, report.BlockedCount);
    }

    // --- AC: parser splits multi-claim text with mixed citations into separate claims ---

    [Fact]
    public void Parser_SplitsMultiClaimText_IntoSeparClaimsWithOwnCitations()
    {
        var text =
            "Rent is \"$4,900/month\" [1]. Parking adds $150 [2].\n" +
            "The gym is open 24/7 [3].\n" +
            "No citation sentence here.";

        var claims = CitationParser.Parse(text);

        Assert.Equal(4, claims.Count);
        Assert.Equal([1], claims[0].Citations);
        Assert.Equal([2], claims[1].Citations);
        Assert.Equal([3], claims[2].Citations);
        Assert.Empty(claims[3].Citations);
        Assert.Contains("Rent is", claims[0].Text);
        Assert.Contains("Parking adds $150", claims[1].Text);
        Assert.Contains("The gym is open 24/7", claims[2].Text);
        Assert.Contains("No citation sentence here", claims[3].Text);
    }

    [Fact]
    public void Parser_DeduplicatesRepeatedCitations()
    {
        var claims = CitationParser.Parse("Rent is \"$4,900/month\" [1] [1] [2] [1].");

        var claim = Assert.Single(claims);
        Assert.Equal([1, 2], claim.Citations);
    }

    [Fact]
    public void Parser_EmptyOrWhitespaceText_YieldsNoClaims()
    {
        Assert.Empty(CitationParser.Parse(""));
        Assert.Empty(CitationParser.Parse("   \n  \n"));
    }

    // --- AC: no LLM calls required for verification — pure deterministic rules ---

    [Fact]
    public void Verifier_HasNoChatClientOrEmbeddingClientDependency()
    {
        var constructorParamTypes = typeof(CitationVerifier).GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType)
            .ToList();

        Assert.DoesNotContain(constructorParamTypes, t => typeof(IChatClient).IsAssignableFrom(t));
        Assert.DoesNotContain(constructorParamTypes, t => typeof(IEmbeddingClient).IsAssignableFrom(t));
    }

    // --- Conservative matching behavior for long spans ---

    [Fact]
    public void LongSpanMatchesWithFuzzySimilarity_AtLeastThreshold()
    {
        var span = "The tenant shall pay rent on the first day of each calendar month";
        var claims = CitationParser.Parse($"\"{span}\" per the lease [1].");
        // Source says "every" where the claim says "each" (containment fails),
        // but the similarity of the matching window is well above the 0.85 threshold.
        var sources = Sources(Src(1, "doc-1", "lease.pdf",
            "the tenant shall pay rent on the first day of every calendar month to the landlord."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Verified, claim.Label);
    }

    [Fact]
    public void ShortNumberSpans_RequireExactContainment_NoFuzzyConfusion()
    {
        // "$4,900" must NOT fuzzy-match "$5,900" (short spans require verbatim containment).
        var claims = CitationParser.Parse("The rent is \"$4,900\" per the lease [1].");
        var sources = Sources(Src(1, "doc-1", "quote.pdf", "The updated quote says the monthly rent is $5,900/month."));

        var report = new CitationVerifier().Verify(claims, sources);

        var claim = Assert.Single(report.Claims);
        Assert.Equal(TrustLabel.Unverified, claim.Label);
        Assert.Equal("quoted span not found in cited source", claim.Reason);
    }
}
