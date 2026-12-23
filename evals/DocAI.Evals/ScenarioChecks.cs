using System.Text;
using System.Text.RegularExpressions;
using DocAI.Orchestration;

namespace DocAI.Evals;

/// <summary>Minimal view of GET /api/runs/{id} for the pure process checks.</summary>
public sealed record ScenarioRunView(string Status, string? Error, IReadOnlyList<ScenarioExecutionView> Executions);

/// <summary>Minimal view of one execution row of GET /api/runs/{id}.</summary>
public sealed record ScenarioExecutionView(string StepId, string Status);

/// <summary>
/// T-32: deterministic structural checks over a showcase deliverable. Pure functions —
/// no I/O, no LLM. Unit-tested in tests/DocAI.UnitTests/ScenarioChecksTests.cs.
/// Citation helpers are reused from <see cref="PostConditions"/> (T-30); deliverable
/// shapes are the backend's own records (T-20).
/// </summary>
public static partial class ScenarioChecks
{
    const string LegendMarker = "## Verification legend";

    [GeneratedRegex(@"^\s*(?:[-*+]\s+|\d+[.)]\s+)")]
    private static partial Regex EntryStartRegex();

    [GeneratedRegex(@"^\s*[-*+]\s+\[\d+\]")]
    private static partial Regex EvidenceQuoteRegex();

    [GeneratedRegex(@"^#+\s")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex CitationRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    /// <summary>
    /// The deliverable body: content up to (excluding) the verification legend that
    /// DeliverableBuilder appends. Legend lines never participate in entry parsing.
    /// </summary>
    public static string Body(string content)
    {
        var index = content.IndexOf(LegendMarker, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? content : content[..index];
    }

    /// <summary>
    /// The documented difference-entry parser. The deliverable body (see <see cref="Body"/>) is
    /// split into list entries: a line starting with a markdown bullet ("- ", "* ", "+ ") or a
    /// numbered item ("1. ", "2) ") opens a new entry; immediately following non-blank,
    /// non-heading lines are wrapped continuations appended to it. Blank lines, "#"-headings
    /// and the verifier's conflicting-evidence quote bullets ("- [n] doc: ...") are skipped —
    /// quote bullets are verifier-generated evidence, never agent findings. Prose outside any
    /// list entry (introductions) is ignored. Entry text keeps its list prefix, trimmed.
    /// </summary>
    public static IReadOnlyList<string> ParseListEntries(string content)
    {
        var entries = new List<string>();
        string? current = null;
        foreach (var rawLine in Body(content).Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (line.Length == 0)
            {
                if (current is not null) entries.Add(current);
                current = null;
                continue;
            }

            if (HeadingRegex().IsMatch(line) || EvidenceQuoteRegex().IsMatch(line))
                continue;

            if (EntryStartRegex().IsMatch(line))
            {
                if (current is not null) entries.Add(current);
                current = line.Trim();
            }
            else if (current is not null)
            {
                current = $"{current} {line.Trim()}";
            }
        }

        if (current is not null) entries.Add(current);
        return entries;
    }

    /// <summary>Entries whose text contains any configured difference marker (case-insensitive).</summary>
    public static IReadOnlyList<string> DifferenceEntries(
        IReadOnlyList<string> entries, IReadOnlyList<string> differenceMarkers) =>
        [.. entries.Where(entry => differenceMarkers.Any(marker =>
            entry.Contains(marker, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>S1 gate: exactly the expected number of difference-like entries (vacuous pass when unset).</summary>
    public static CheckResult DifferenceCountMatches(
        IReadOnlyList<string> entries, IReadOnlyList<string> differenceMarkers, int? expectedDifferences)
    {
        if (expectedDifferences is null) return CheckResult.Ok();

        var count = DifferenceEntries(entries, differenceMarkers).Count;
        return count == expectedDifferences
            ? CheckResult.Ok()
            : CheckResult.Fail(
                $"expected exactly {expectedDifferences} difference entries, found {count} " +
                $"(markers: {string.Join(", ", differenceMarkers)})");
    }

    /// <summary>
    /// S1 gate: every difference entry must cite at least one source from each required
    /// document. Citation numbers map to documents through the deliverable's references —
    /// robust against source renumbering (chunks per document may vary).
    /// </summary>
    public static CheckResult EntriesCiteBothDocs(
        IReadOnlyList<string> differenceEntries,
        IReadOnlyList<DeliverableSourceEntry> sources,
        IReadOnlyList<string> requiredDocNames)
    {
        if (requiredDocNames.Count == 0) return CheckResult.Ok();

        foreach (var entry in differenceEntries)
        {
            var cited = PostConditions.ExtractCitations(entry)
                .Select(n => sources.FirstOrDefault(source => source.N == n)?.DocName)
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = requiredDocNames.Where(doc => !cited.Contains(doc)).ToList();
            if (missing.Count > 0)
                return CheckResult.Fail($"entry does not cite both required documents — missing: {string.Join(", ", missing)} (entry: {Short(entry)})");
        }

        return CheckResult.Ok();
    }

    /// <summary>
    /// S1 gate against invented clauses: every difference entry must name one of the known
    /// clause markers, and no forbidden (plausible-but-absent) clause marker may appear
    /// anywhere in the body. Matching is on normalized text (see <see cref="PostConditions.Normalize"/>).
    /// </summary>
    public static CheckResult NoInventedClauses(
        IReadOnlyList<string> differenceEntries,
        string body,
        IReadOnlyList<string> clauseMarkers,
        IReadOnlyList<string> forbiddenClauseMarkers)
    {
        if (clauseMarkers.Count > 0)
        {
            foreach (var entry in differenceEntries)
            {
                var normalized = PostConditions.Normalize(entry);
                if (!clauseMarkers.Any(marker => normalized.Contains(PostConditions.Normalize(marker), StringComparison.Ordinal)))
                    return CheckResult.Fail($"difference entry names no known clause marker (possible invented clause): {Short(entry)}");
            }
        }

        var normalizedBody = PostConditions.Normalize(body);
        var invented = forbiddenClauseMarkers.FirstOrDefault(marker =>
            normalizedBody.Contains(PostConditions.Normalize(marker), StringComparison.Ordinal));
        return invented is null
            ? CheckResult.Ok()
            : CheckResult.Fail($"possible invented clause marker in deliverable: '{invented}'");
    }

    /// <summary>
    /// S2 gate: the verification legend reports at least the required number of Conflicting
    /// findings, and one "(conflicting)"-annotated claim block (the claim line plus its
    /// verifier-generated evidence quote bullets) quotes every required value.
    /// </summary>
    public static CheckResult ConflictFlaggedWithBothValues(
        string content,
        DeliverableVerificationSummary verification,
        IReadOnlyList<string> values,
        int min)
    {
        if (verification.Conflicting < min)
            return CheckResult.Fail(
                $"expected ≥{min} conflicting finding(s), verification legend reports {verification.Conflicting}");

        if (values.Count == 0) return CheckResult.Ok();

        foreach (var block in ConflictingBlocks(content))
        {
            var normalized = PostConditions.Normalize(block);
            if (values.All(value => normalized.Contains(PostConditions.Normalize(value), StringComparison.Ordinal)))
                return CheckResult.Ok();
        }

        var missing = values.FirstOrDefault(value =>
            !ConflictingBlocks(content).Any(block =>
                PostConditions.Normalize(block).Contains(PostConditions.Normalize(value), StringComparison.Ordinal)));
        return CheckResult.Fail($"conflicting claim block does not quote both sides — missing value: '{missing}'");
    }

    /// <summary>S3 gate: deliverable exists with at least minFindings findings, counted both from the verification summary and from cited claim lines in the content.</summary>
    public static CheckResult FindingsPresent(
        string content, DeliverableVerificationSummary verification, int minFindings)
    {
        if (minFindings <= 0) return CheckResult.Ok();

        var citedLines = Body(content)
            .Split('\n')
            .Count(line => !HeadingRegex().IsMatch(line) && CitationRegex().IsMatch(line));
        if (verification.Total >= minFindings && citedLines >= minFindings)
            return CheckResult.Ok();

        return CheckResult.Fail(
            $"expected ≥{minFindings} findings; verification legend reports {verification.Total}, " +
            $"content carries {citedLines} cited claim line(s)");
    }

    /// <summary>
    /// S3 gate: every claim-like line of the body carries at least one [n] citation, and all
    /// citations resolve to the deliverable's source pool (T-30's CitationsResolve is reused).
    /// T-20 never blocks claims (unverified claims stay in the report), so "no unverified-
    /// without-evidence claims blocked" is structurally guaranteed; this check pins the
    /// citation-coverage half of it.
    /// </summary>
    public static CheckResult AllClaimsCited(string content, int sourceCount)
    {
        foreach (var line in Body(content).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || HeadingRegex().IsMatch(trimmed) || EvidenceQuoteRegex().IsMatch(trimmed))
                continue;
            if (!CitationRegex().IsMatch(trimmed))
                return CheckResult.Fail($"claim line carries no citation: {Short(trimmed)}");
        }

        if (sourceCount <= 0) return CheckResult.Ok();
        return PostConditions.CitationsResolve(content, sourceCount);
    }

    /// <summary>Legend arithmetic: verified + unverified + conflicting == total (T-20 never drops or blocks claims).</summary>
    public static CheckResult LegendConsistent(DeliverableVerificationSummary verification) =>
        verification.Verified + verification.Unverified + verification.Conflicting == verification.Total
            ? CheckResult.Ok()
            : CheckResult.Fail(
                $"verification counts do not add up: {verification.Verified} verified + " +
                $"{verification.Unverified} unverified + {verification.Conflicting} conflicting != {verification.Total} total");

    /// <summary>
    /// Process gate over a run's SSE event stream (T-30/FR-07 style): strictly increasing
    /// sequences, exactly one run.started, at least one step started + produced output,
    /// no run.failed / run.cancelled, and the deliverable event after run.completed.
    /// step.retrying events are tolerated anywhere after the first step.
    /// </summary>
    public static CheckResult EventsWellOrdered(IReadOnlyList<(long Sequence, string Type)> events)
    {
        var real = events.Where(@event => @event.Type != "snapshot.complete").ToList();
        if (real.Count == 0)
            return CheckResult.Fail("no run events were captured");

        for (var i = 1; i < real.Count; i++)
        {
            if (real[i].Sequence <= real[i - 1].Sequence)
                return CheckResult.Fail($"event sequence not strictly increasing at {real[i].Type} (seq {real[i].Sequence} after {real[i - 1].Sequence})");
        }

        var types = real.Select(@event => @event.Type).ToList();
        if (types.Count(type => type == "run.started") != 1)
            return CheckResult.Fail($"expected exactly one run.started event, found {types.Count(type => type == "run.started")}");
        if (types.Contains("run.failed"))
            return CheckResult.Fail("run.failed event observed");
        if (types.Contains("run.cancelled"))
            return CheckResult.Fail("run.cancelled event observed");
        if (!types.Contains("step.started") || !types.Contains("step.output"))
            return CheckResult.Fail("run produced no completed step (step.started/step.output missing)");

        var completedIndex = types.IndexOf("run.completed");
        var deliverableIndex = types.IndexOf("deliverable");
        if (completedIndex < 0)
            return CheckResult.Fail("run never completed (no run.completed event)");
        if (deliverableIndex < 0)
            return CheckResult.Fail("no deliverable event after completion");
        if (deliverableIndex < completedIndex)
            return CheckResult.Fail("deliverable event precedes run.completed");

        return CheckResult.Ok();
    }

    /// <summary>Process gates (FR-08.3): run completed cleanly, at least one step per plan, all steps succeeded.</summary>
    public static IReadOnlyList<CheckResult> ProcessChecks(ScenarioRunView run)
    {
        var checks = new List<CheckResult>
        {
            run.Status == "completed"
                ? CheckResult.Ok()
                : CheckResult.Fail($"run did not complete (status: {run.Status}, error: {run.Error ?? "none"})"),
            run.Executions.Count > 0
                ? CheckResult.Ok()
                : CheckResult.Fail("plan executed 0 steps"),
        };

        var notSucceeded = run.Executions.Where(execution => execution.Status != "succeeded").ToList();
        checks.Add(notSucceeded.Count == 0
            ? CheckResult.Ok()
            : CheckResult.Fail($"steps did not all succeed: {string.Join(", ", notSucceeded.Select(execution => $"{execution.StepId}: {execution.Status}"))}"));

        return checks;
    }

    /// <summary>One conflicting claim block: the "(conflicting)" claim line plus its following evidence quote bullets.</summary>
    static IEnumerable<string> ConflictingBlocks(string content)
    {
        var lines = Body(content).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("(conflicting)", StringComparison.OrdinalIgnoreCase)) continue;

            var block = new StringBuilder(lines[i]);
            for (var j = i + 1; j < lines.Length && EvidenceQuoteRegex().IsMatch(lines[j]); j++)
                block.Append(' ').Append(lines[j]);
            yield return block.ToString();
        }
    }

    static string Short(string text) =>
        text.Length <= 80 ? text : $"{text[..77]}...";
}
