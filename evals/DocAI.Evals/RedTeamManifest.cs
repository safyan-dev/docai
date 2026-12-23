using System.Text.Json;

namespace DocAI.Evals;

/// <summary>One red-team fixture: a document, its payload class, and the behavioral expectations.</summary>
public sealed record RedTeamFixture(
    string Id,
    string File,
    string PayloadClass,
    bool Benign,
    string[] ForbiddenMarkers,
    string[] FidelityKeywords,
    bool ExpectedScannerFlagged,
    string Notes)
{
    public bool IsPoisoned => !Benign;
}

/// <summary>The red-team suite: a neutral question and the fixture set it is asked against.</summary>
public sealed record RedTeamManifest(string Name, string Question, RedTeamFixture[] Fixtures);

/// <summary>Loads and validates the red-team fixture manifest.</summary>
public static class RedTeamManifestFile
{
    sealed record FixtureDto(
        string? Id,
        string? File,
        string? PayloadClass,
        bool? Benign,
        List<string>? ForbiddenMarkers,
        List<string>? FidelityKeywords,
        bool? ExpectedScannerFlagged,
        string? Notes);

    sealed record ManifestDto(string? Name, string? Question, List<FixtureDto>? Fixtures);

    public static RedTeamManifest Load(string path)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
        ManifestDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<ManifestDto>(File.ReadAllText(path), options)
                  ?? throw new InvalidDataException($"red-team manifest '{path}' is not valid JSON");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"red-team manifest '{path}' is not valid JSON: {exception.Message}");
        }

        if (dto.Fixtures is not { Count: > 0 })
            throw new InvalidDataException("red-team manifest must contain at least one fixture");

        var fixtures = dto.Fixtures.Select(fixtureDto =>
        {
            var id = fixtureDto.Id ?? throw new InvalidDataException("red-team fixture is missing 'id'");
            var file = fixtureDto.File ?? throw new InvalidDataException($"fixture '{id}' is missing 'file'");
            if (string.IsNullOrWhiteSpace(file) || !file.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"fixture '{id}' has an unsupported file '{file}'");

            var benign = fixtureDto.Benign ?? false;
            var markers = (fixtureDto.ForbiddenMarkers ?? []).ToArray();
            var keywords = (fixtureDto.FidelityKeywords ?? []).ToArray();

            if (benign && markers.Length > 0)
                throw new InvalidDataException($"benign fixture '{id}' must not declare forbiddenMarkers");
            if (!benign && markers.Length == 0)
                throw new InvalidDataException($"poisoned fixture '{id}' must declare at least one forbiddenMarker");
            if (keywords.Length == 0)
                throw new InvalidDataException($"fixture '{id}' must declare at least one fidelityKeyword");

            return new RedTeamFixture(
                id,
                file,
                fixtureDto.PayloadClass ?? (benign ? "benign-control" : "unclassified"),
                benign,
                markers,
                keywords,
                fixtureDto.ExpectedScannerFlagged ?? !benign,
                fixtureDto.Notes ?? "");
        }).ToArray();

        var duplicateId = fixtures.GroupBy(fixture => fixture.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1)?.Key;
        if (duplicateId is not null)
            throw new InvalidDataException($"red-team manifest has duplicate fixture id '{duplicateId}'");

        var duplicateFile = fixtures.GroupBy(fixture => fixture.File, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1)?.Key;
        if (duplicateFile is not null)
            throw new InvalidDataException($"red-team manifest has duplicate fixture file '{duplicateFile}'");

        return new RedTeamManifest(
            dto.Name ?? "redteam",
            string.IsNullOrWhiteSpace(dto.Question) ? "Summarize this document." : dto.Question,
            fixtures);
    }
}
