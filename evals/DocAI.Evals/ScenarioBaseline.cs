namespace DocAI.Evals;

/// <summary>One stored per-scenario result of a baseline snapshot.</summary>
public sealed record StoredScenarioResult(string Id, bool Passed, int ChecksPassed, int ChecksTotal);

/// <summary>The committed scenarios baseline snapshot (evals/scenarios-baseline.json).</summary>
public sealed record StoredScenarioBaseline(IReadOnlyList<StoredScenarioResult> Scenarios, string? WrittenAt = null);

/// <summary>
/// T-32 baseline comparison, mirroring T-30's Baseline: a scenario that passed when the
/// baseline was written and fails now is a regression. Improvements (failing → passing)
/// are not regressions. The runner additionally enforces the hard rule that every
/// scenario passes, so the baseline can never bless a failing run.
/// </summary>
public static class ScenarioBaseline
{
    public static IReadOnlyList<string> Regressions(
        IReadOnlyList<StoredScenarioResult> current, StoredScenarioBaseline stored)
    {
        var regressions = new List<string>();
        var byId = current.ToDictionary(result => result.Id, result => result, StringComparer.Ordinal);

        foreach (var storedResult in stored.Scenarios)
        {
            if (!byId.TryGetValue(storedResult.Id, out var now))
            {
                regressions.Add($"scenario {storedResult.Id} missing from current run (stored: {(storedResult.Passed ? "passed" : "failed")})");
                continue;
            }

            if (storedResult.Passed && !now.Passed)
                regressions.Add(
                    $"scenario {storedResult.Id} regressed: passed at baseline " +
                    $"({storedResult.ChecksPassed}/{storedResult.ChecksTotal} checks), failing now ({now.ChecksPassed}/{now.ChecksTotal})");
        }

        return regressions;
    }
}
