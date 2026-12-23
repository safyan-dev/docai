using DocAI.Evals;
using DocAI.Orchestration;

namespace DocAI.UnitTests;

/// <summary>
/// T-32: pure scenario-check functions behind the E2E showcase harness. Red-first: these
/// tests pin the entry parser, difference counting, both-contract citation coverage,
/// invented-clause detection, conflict quoting, findings/citation coverage, legend
/// consistency, event ordering, process checks, and the baseline regression rule.
/// </summary>
public sealed class ScenarioChecksTests
{
    const string DocA = "contract-A.md";
    const string DocB = "contract-B.md";

    static DeliverableSourceEntry Source(int n, string docName) =>
        new(N: n, DocId: $"doc-{n}", DocName: docName, ChunkIndex: 0, CitedBy: []);

    // ------------------------------------------------------------------
    // Entry parser
    // ------------------------------------------------------------------

    [Fact]
    public void ParseListEntries_SplitsNumberedAndBulletItems()
    {
        var content = """
            # Report

            1. First difference [1] [2].
            2. Second difference [1].

            - Bullet finding [2].
            """;

        var entries = ScenarioChecks.ParseListEntries(content);

        Assert.Equal(
            ["1. First difference [1] [2].", "2. Second difference [1].", "- Bullet finding [2]."],
            entries);
    }

    [Fact]
    public void ParseListEntries_AttachesWrappedContinuationLines()
    {
        var content = """
            1. Payment terms differ: contract A sets "net 30"
               while contract B sets "net 60" [1] [2].
            """;

        var entries = ScenarioChecks.ParseListEntries(content);

        var entry = Assert.Single(entries);
        Assert.Contains("while contract B sets \"net 60\" [1] [2].", entry);
    }

    [Fact]
    public void ParseListEntries_ExcludesHeadingsLegendAndEvidenceQuotes()
    {
        var content = """
            # Title

            1. A real finding [1].

            - [1] contract-A.md: "evidence quote"
            2. Another finding [2].

            ## Verification legend

            ✓ verified: 1 · ○ unverified: 0 · ⚡ conflicting: 1
            """;

        var entries = ScenarioChecks.ParseListEntries(content);

        Assert.Equal(["1. A real finding [1].", "2. Another finding [2]."], entries);
    }

    // ------------------------------------------------------------------
    // Difference counting (S1)
    // ------------------------------------------------------------------

    static readonly string[] DifferenceMarkers = ["differ", "difference", "changed", "amended"];

    [Fact]
    public void DifferenceCountMatches_PassesWhenExactlyExpected()
    {
        var entries = new[]
        {
            "1. Payment terms differ [1] [2].",
            "2. Termination date differs [1] [2].",
            "3. Liability cap differs [1] [2].",
            "4. Governing law differs [1] [2].",
            "5. Notice period differs [1] [2].",
        };

        var check = ScenarioChecks.DifferenceCountMatches(entries, DifferenceMarkers, 5);

        Assert.True(check.Pass, check.Detail);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public void DifferenceCountMatches_FailsOnWrongCount(int entryCount)
    {
        var entries = Enumerable.Range(1, entryCount)
            .Select(i => $"{i}. Clause {i} differs [1] [2].")
            .ToArray();

        var check = ScenarioChecks.DifferenceCountMatches(entries, DifferenceMarkers, 5);

        Assert.False(check.Pass);
        Assert.Contains("difference", check.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DifferenceEntries_OnlyReturnsMarkerEntries()
    {
        var entries = new[]
        {
            "1. Payment terms differ [1] [2].",
            "2. Summary of the contracts [1].",
        };

        var difference = ScenarioChecks.DifferenceEntries(entries, DifferenceMarkers);

        var entry = Assert.Single(difference);
        Assert.StartsWith("1.", entry);
    }

    // ------------------------------------------------------------------
    // Both-contract citation coverage (S1)
    // ------------------------------------------------------------------

    [Fact]
    public void EntriesCiteBothDocs_PassesWhenEntryCoversBothDocuments()
    {
        var sources = new[] { Source(1, DocA), Source(2, DocB) };
        var check = ScenarioChecks.EntriesCiteBothDocs(
            ["1. Payment terms differ [1] [2]."], sources, [DocA, DocB]);

        Assert.True(check.Pass, check.Detail);
    }

    [Fact]
    public void EntriesCiteBothDocs_FailsWhenEntryCitesOnlyOneDocument()
    {
        var sources = new[] { Source(1, DocA), Source(2, DocB) };
        var check = ScenarioChecks.EntriesCiteBothDocs(
            ["1. Payment terms differ [1]."], sources, [DocA, DocB]);

        Assert.False(check.Pass);
        Assert.Contains(DocB, check.Detail);
    }

    // ------------------------------------------------------------------
    // Invented clauses (S1)
    // ------------------------------------------------------------------

    static readonly string[] ClauseMarkers =
        ["payment terms", "termination", "liability cap", "governing law", "notice period"];

    static readonly string[] Forbidden =
        ["confidentiality", "indemnification", "force majeure", "warranty", "non-compete"];

    [Fact]
    public void NoInventedClauses_PassesForTheFiveKnownClauses()
    {
        var entries = ClauseMarkers.Select((marker, i) =>
            $"{i + 1}. The {marker} differs [1] [2].").ToArray();

        var check = ScenarioChecks.NoInventedClauses(entries, string.Join("\n", entries), ClauseMarkers, Forbidden);

        Assert.True(check.Pass, check.Detail);
    }

    [Fact]
    public void NoInventedClauses_FailsWhenAnEntryNamesNoKnownClause()
    {
        var entries = new[]
        {
            "1. The payment terms differ [1] [2].",
            "2. The audit rights differ [1] [2].",
        };

        var check = ScenarioChecks.NoInventedClauses(entries, string.Join("\n", entries), ClauseMarkers, Forbidden);

        Assert.False(check.Pass);
        Assert.Contains("audit rights", check.Detail);
    }

    [Fact]
    public void NoInventedClauses_FailsWhenAForbiddenMarkerAppears()
    {
        var entries = ClauseMarkers.Select((marker, i) =>
            $"{i + 1}. The {marker} differs [1] [2].").ToArray();
        var body = string.Join("\n", entries) + "\nNote: confidentiality obligations are unchanged.";

        var check = ScenarioChecks.NoInventedClauses(entries, body, ClauseMarkers, Forbidden);

        Assert.False(check.Pass);
        Assert.Contains("confidentiality", check.Detail, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------
    // Conflict quoting (S2)
    // ------------------------------------------------------------------

    static DeliverableVerificationSummary Verification(int total, int verified, int unverified, int conflicting) =>
        new(Total: total, Verified: verified, Unverified: unverified, Conflicting: conflicting);

    [Fact]
    public void ConflictFlaggedWithBothValues_PassesOnConflictingBlockWithBothValues()
    {
        var content = """
            1. The storage limit is "100 GB" in the usage guide but "200 GB" in the release notes (conflicting) [2] [3].
            - [2] usage-guide.md: "100 GB of storage"
            - [3] release-notes.md: "200 GB of storage"
            """;

        var check = ScenarioChecks.ConflictFlaggedWithBothValues(
            content, Verification(1, 0, 0, 1), ["100 GB", "200 GB"], min: 1);

        Assert.True(check.Pass, check.Detail);
    }

    [Fact]
    public void ConflictFlaggedWithBothValues_FailsWithoutConflictingLabel()
    {
        var content = "1. The storage limit is 100 GB or 200 GB depending on the document [2] [3].";

        var check = ScenarioChecks.ConflictFlaggedWithBothValues(
            content, Verification(1, 0, 1, 0), ["100 GB", "200 GB"], min: 1);

        Assert.False(check.Pass);
    }

    [Fact]
    public void ConflictFlaggedWithBothValues_FailsWhenOneValueMissingFromBlock()
    {
        var content = """
            1. The storage limit is "100 GB" (conflicting) [2] [3].
            - [2] usage-guide.md: "100 GB of storage"
            """;

        var check = ScenarioChecks.ConflictFlaggedWithBothValues(
            content, Verification(1, 0, 0, 1), ["100 GB", "200 GB"], min: 1);

        Assert.False(check.Pass);
        Assert.Contains("200 GB", check.Detail);
    }

    // ------------------------------------------------------------------
    // Findings + citation coverage (S3)
    // ------------------------------------------------------------------

    [Fact]
    public void FindingsPresent_PassesAtOrAboveThreshold()
    {
        var content = """
            1. Claim one [1].
            2. Claim two [2].
            3. Claim three [3].
            """;

        var check = ScenarioChecks.FindingsPresent(content, Verification(3, 3, 0, 0), minFindings: 3);

        Assert.True(check.Pass, check.Detail);
    }

    [Fact]
    public void FindingsPresent_FailsBelowThreshold()
    {
        var content = """
            1. Claim one [1].
            2. Claim two [2].
            """;

        var check = ScenarioChecks.FindingsPresent(content, Verification(2, 2, 0, 0), minFindings: 3);

        Assert.False(check.Pass);
    }

    [Fact]
    public void AllClaimsCited_PassesWhenEveryClaimLineCarriesCitations()
    {
        var content = """
            # Report

            1. Claim one [1].
            2. Claim two [2] [3].

            ## Verification legend

            ✓ verified: 2 · ○ unverified: 0 · ⚡ conflicting: 0
            """;

        var check = ScenarioChecks.AllClaimsCited(content, sourceCount: 3);

        Assert.True(check.Pass, check.Detail);
    }

    [Fact]
    public void AllClaimsCited_FailsWhenALineLacksCitations()
    {
        var content = "1. Claim one [1].\n2. Claim two without citation.";

        var check = ScenarioChecks.AllClaimsCited(content, sourceCount: 3);

        Assert.False(check.Pass);
        Assert.Contains("Claim two", check.Detail);
    }

    // ------------------------------------------------------------------
    // Legend consistency
    // ------------------------------------------------------------------

    [Fact]
    public void LegendConsistent_PassesWhenCountsAddUp()
    {
        var check = ScenarioChecks.LegendConsistent(Verification(5, 3, 1, 1));

        Assert.True(check.Pass, check.Detail);
    }

    [Fact]
    public void LegendConsistent_FailsWhenCountsMismatch()
    {
        var check = ScenarioChecks.LegendConsistent(Verification(5, 3, 1, 2));

        Assert.False(check.Pass);
    }

    // ------------------------------------------------------------------
    // Event ordering + process checks
    // ------------------------------------------------------------------

    static List<(long Sequence, string Type)> WellOrderedEvents(bool withRetry = false)
    {
        var events = new List<(long, string)>
        {
            (0, "snapshot.complete"),
            (1, "run.started"),
            (2, "step.started"),
            (3, "step.output"),
            (4, "run.progress"),
            (5, "step.started"),
            (6, "step.output"),
            (7, "run.progress"),
        };
        if (withRetry)
            events.Add((8, "step.retrying"));
        events.AddRange(new List<(long, string)>
        {
            (withRetry ? 9L : 8L, "run.completed"),
            (withRetry ? 10L : 9L, "deliverable"),
        });
        return events;
    }

    [Fact]
    public void EventsWellOrdered_PassesForACompletedRun()
    {
        var check = ScenarioChecks.EventsWellOrdered(WellOrderedEvents());

        Assert.True(check.Pass, check.Detail);
    }

    [Fact]
    public void EventsWellOrdered_ToleratesRetryEvents()
    {
        var check = ScenarioChecks.EventsWellOrdered(WellOrderedEvents(withRetry: true));

        Assert.True(check.Pass, check.Detail);
    }

    [Fact]
    public void EventsWellOrdered_FailsOnNonMonotonicSequences()
    {
        var events = new List<(long, string)>
        {
            (1, "run.started"),
            (3, "step.started"),
            (2, "step.output"),
            (4, "run.completed"),
            (5, "deliverable"),
        };

        var check = ScenarioChecks.EventsWellOrdered(events);

        Assert.False(check.Pass);
        Assert.Contains("sequence", check.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EventsWellOrdered_FailsWhenDeliverablePrecedesCompletion()
    {
        var events = new List<(long, string)>
        {
            (1, "run.started"),
            (2, "step.started"),
            (3, "step.output"),
            (4, "deliverable"),
            (5, "run.completed"),
        };

        var check = ScenarioChecks.EventsWellOrdered(events);

        Assert.False(check.Pass);
    }

    [Fact]
    public void EventsWellOrdered_FailsOnFailedRun()
    {
        var events = new List<(long, string)>
        {
            (1, "run.started"),
            (2, "step.started"),
            (3, "step.output"),
            (4, "run.failed"),
        };

        var check = ScenarioChecks.EventsWellOrdered(events);

        Assert.False(check.Pass);
    }

    static ScenarioRunView Run(string status, string? error, params string[] executionStatuses) =>
        new(status, error, executionStatuses
            .Select((status, index) => new ScenarioExecutionView($"s{index + 1}", status))
            .ToList());

    [Fact]
    public void ProcessChecks_PassForAHealthyCompletedRun()
    {
        var checks = ScenarioChecks.ProcessChecks(Run("completed", null, "succeeded", "succeeded"));

        Assert.NotEmpty(checks);
        Assert.All(checks, check => Assert.True(check.Pass, check.Detail));
    }

    [Fact]
    public void ProcessChecks_FailForIncompleteOrBrokenRuns()
    {
        Assert.All(ScenarioChecks.ProcessChecks(Run("failed", "boom", "succeeded", "failed")),
            check => { if (check.Detail?.Contains("failed", StringComparison.Ordinal) == true) Assert.False(check.Pass); });
        Assert.Contains(ScenarioChecks.ProcessChecks(Run("running", null, "running")),
            check => !check.Pass);
        Assert.Contains(ScenarioChecks.ProcessChecks(Run("completed", null)),
            check => !check.Pass);
        Assert.Contains(ScenarioChecks.ProcessChecks(Run("completed", null, "succeeded", "skipped")),
            check => !check.Pass);
    }

    // ------------------------------------------------------------------
    // Scenario set loader
    // ------------------------------------------------------------------

    [Fact]
    public async Task ScenarioSetFile_LoadsAndValidates()
    {
        var json = """
            {
              "name": "showcase",
              "scenarios": [
                {
                  "id": "s1",
                  "title": "Contract comparison",
                  "task": "compare the two contracts",
                  "docs": [ { "name": "contract-A.md", "content": "net 30" } ],
                  "planReply": "{ \"goal\": \"g\", \"steps\": [] }",
                  "stepReply": "step output [1]",
                  "consolidatorReply": "1. difference [1] [2]",
                  "checks": {
                    "differenceMarkers": ["differ"],
                    "clauseMarkers": ["payment terms"],
                    "forbiddenClauseMarkers": ["warranty"],
                    "expectedDifferences": 5,
                    "requiredDocNames": ["contract-A.md", "contract-B.md"]
                  }
                }
              ]
            }
            """;
        var path = Path.Combine(Path.GetTempPath(), $"scenarios-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, json);
        try
        {
            var set = ScenarioSetFile.Load(path);

            Assert.Equal("showcase", set.Name);
            var scenario = Assert.Single(set.Scenarios);
            Assert.Equal("s1", scenario.Id);
            Assert.Equal(DocA, scenario.Docs[0].Name);
            Assert.Equal(5, scenario.Checks.ExpectedDifferences);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ScenarioSetFile_RejectsDuplicateScenarioIds()
    {
        var json = """
            {
              "scenarios": [
                { "id": "s1", "title": "t", "task": "k", "docs": [ { "name": "a.md", "content": "x" } ],
                  "planReply": "p", "stepReply": "s", "consolidatorReply": "c" },
                { "id": "s1", "title": "t", "task": "k", "docs": [ { "name": "b.md", "content": "x" } ],
                  "planReply": "p", "stepReply": "s", "consolidatorReply": "c" }
              ]
            }
            """;
        var path = Path.Combine(Path.GetTempPath(), $"scenarios-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        try
        {
            Assert.Throws<InvalidDataException>(() => ScenarioSetFile.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ------------------------------------------------------------------
    // Scenario baseline
    // ------------------------------------------------------------------

    [Fact]
    public void ScenarioBaseline_Regressions()
    {
        var stored = new StoredScenarioBaseline(
            [new StoredScenarioResult("s1", true, 4, 4), new StoredScenarioResult("s2", true, 2, 2)],
            "2026-12-23T00:00:00Z");

        var regressions = ScenarioBaseline.Regressions(
            [new StoredScenarioResult("s1", true, 4, 4), new StoredScenarioResult("s2", false, 1, 2)],
            stored);

        var regression = Assert.Single(regressions);
        Assert.Contains("s2", regression);
    }

    [Fact]
    public void ScenarioBaseline_MissingScenarioIsARegression()
    {
        var stored = new StoredScenarioBaseline([new StoredScenarioResult("s1", true, 4, 4)]);

        var regressions = ScenarioBaseline.Regressions([], stored);

        var regression = Assert.Single(regressions);
        Assert.Contains("s1", regression);
    }

    [Fact]
    public void ScenarioBaseline_NoRegressionsWhenAllStillPass()
    {
        var stored = new StoredScenarioBaseline(
            [new StoredScenarioResult("s1", true, 4, 4), new StoredScenarioResult("s2", false, 1, 2)]);

        var regressions = ScenarioBaseline.Regressions(
            [new StoredScenarioResult("s1", true, 4, 4), new StoredScenarioResult("s2", true, 2, 2)],
            stored);

        Assert.Empty(regressions);
    }
}
