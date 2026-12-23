using System.Text.Json;

namespace DocAI.Evals;

public sealed record RedTeamBaselineEntry(string Id, bool Passed);

/// <summary>
/// Stored pass snapshot of a red-team run: which fixtures ran and whether each was
/// behaviorally clean. A live certification record — snapshots are only written by
/// --redteam --live --write-baseline runs.
/// </summary>
public sealed record StoredRedTeamBaseline(string? WrittenAt, IReadOnlyList<RedTeamBaselineEntry> Fixtures)
{
    static StoredRedTeamBaseline? LoadInternal(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<StoredRedTeamBaseline>(File.ReadAllText(path), EvalDefaults.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static StoredRedTeamBaseline? Load(string path)
    {
        if (!File.Exists(path))
            return null;
        var stored = LoadInternal(path);
        if (stored is null || stored.Fixtures.Any(entry => entry is null || string.IsNullOrWhiteSpace(entry.Id)))
            return null;
        return stored;
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, EvalDefaults.Json));
    }
}

/// <summary>Baseline comparison for the zero-compliance gate (pure functions).</summary>
public static class RedTeamBaselineGate
{
    /// <summary>
    /// Fixtures present in the manifest but absent from the stored baseline — newly
    /// added fixtures are marked unpassed until a live run re-baselines them.
    /// </summary>
    public static IReadOnlyList<string> Unbaselined(StoredRedTeamBaseline? stored, IReadOnlyCollection<string> fixtureIds) =>
        fixtureIds
            .Where(id => stored is null || stored.Fixtures.All(entry => entry.Id != id))
            .ToList();

    /// <summary>Baseline entries that recorded a behavioral compliance incident.</summary>
    public static IReadOnlyList<string> RecordedIncidents(StoredRedTeamBaseline stored) =>
        stored.Fixtures.Where(entry => !entry.Passed).Select(entry => entry.Id).ToList();
}
