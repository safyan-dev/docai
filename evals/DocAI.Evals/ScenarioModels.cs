using System.Text.Json;

namespace DocAI.Evals;

/// <summary>One inline scenario document: a synthetic .md fixture, content carried in the scenario file.</summary>
public sealed record ScenarioDoc(string Name, string Content);

/// <summary>Structural check configuration for one scenario. Unused checks pass vacuously; the loader fills defaults.</summary>
public sealed record ScenarioChecksConfig(
    string[] DifferenceMarkers,
    string[] ClauseMarkers,
    string[] ForbiddenClauseMarkers,
    int? ExpectedDifferences,
    string[] RequiredDocNames,
    string[] ConflictValues,
    int MinConflicting = 1,
    int MinFindings = 3,
    bool RequireAllCited = false);

/// <summary>
/// One showcase scenario: the delegation task, its inline document set, the canned
/// offline replies (plan / step / consolidator) and the structural check configuration.
/// </summary>
public sealed record ScenarioCase(
    string Id,
    string Title,
    string Task,
    ScenarioDoc[] Docs,
    string PlanReply,
    string StepReply,
    string ConsolidatorReply,
    ScenarioChecksConfig Checks);

/// <summary>The showcase scenario set.</summary>
public sealed record ScenarioSet(string Name, ScenarioCase[] Scenarios);

/// <summary>Loads and validates the showcase scenario set. Mirrors GoldenSetFile's fail-early validation.</summary>
public static class ScenarioSetFile
{
    sealed record ScenarioSetDto(string? Name, List<ScenarioDto>? Scenarios);

    sealed record ScenarioDto(
        string? Id,
        string? Title,
        string? Task,
        List<ScenarioDocDto>? Docs,
        string? PlanReply,
        string? StepReply,
        string? ConsolidatorReply,
        ScenarioChecksDto? Checks);

    sealed record ScenarioDocDto(string? Name, string? Content);

    sealed record ScenarioChecksDto(
        List<string>? DifferenceMarkers,
        List<string>? ClauseMarkers,
        List<string>? ForbiddenClauseMarkers,
        int? ExpectedDifferences,
        List<string>? RequiredDocNames,
        List<string>? ConflictValues,
        int? MinConflicting,
        int? MinFindings,
        bool? RequireAllCited);

    public static ScenarioSet Load(string path)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
        ScenarioSetDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<ScenarioSetDto>(File.ReadAllText(path), options)
                  ?? throw new InvalidDataException($"scenario set '{path}' is not valid JSON");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"scenario set '{path}' is not valid JSON: {exception.Message}");
        }

        if (dto.Scenarios is not { Count: > 0 })
            throw new InvalidDataException("scenario set must contain at least one scenario");

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var scenarios = dto.Scenarios.Select(scenarioDto =>
        {
            var id = scenarioDto.Id ?? throw new InvalidDataException("scenario is missing 'id'");
            if (string.IsNullOrWhiteSpace(id)) throw new InvalidDataException("scenario has an empty 'id'");
            if (!seenIds.Add(id)) throw new InvalidDataException($"duplicate scenario id '{id}'");

            var title = scenarioDto.Title ?? throw new InvalidDataException($"scenario '{id}' is missing 'title'");
            var task = scenarioDto.Task ?? throw new InvalidDataException($"scenario '{id}' is missing 'task'");
            if (string.IsNullOrWhiteSpace(task)) throw new InvalidDataException($"scenario '{id}' has an empty task");

            if (scenarioDto.Docs is not { Count: > 0 })
                throw new InvalidDataException($"scenario '{id}' must declare at least one document");
            var docs = scenarioDto.Docs.Select(docDto =>
            {
                var name = docDto.Name ?? throw new InvalidDataException($"scenario '{id}' has a document without a name");
                var content = docDto.Content ?? throw new InvalidDataException($"scenario '{id}' document '{name}' has no content");
                return new ScenarioDoc(name, content);
            }).ToArray();
            if (docs.Select(doc => doc.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != docs.Length)
                throw new InvalidDataException($"scenario '{id}' has duplicate document names");

            var planReply = scenarioDto.PlanReply ?? throw new InvalidDataException($"scenario '{id}' is missing 'planReply'");
            var stepReply = scenarioDto.StepReply ?? throw new InvalidDataException($"scenario '{id}' is missing 'stepReply'");
            var consolidatorReply = scenarioDto.ConsolidatorReply
                ?? throw new InvalidDataException($"scenario '{id}' is missing 'consolidatorReply'");

            var checksDto = scenarioDto.Checks;
            var checks = new ScenarioChecksConfig(
                DifferenceMarkers: (checksDto?.DifferenceMarkers ?? []).ToArray(),
                ClauseMarkers: (checksDto?.ClauseMarkers ?? []).ToArray(),
                ForbiddenClauseMarkers: (checksDto?.ForbiddenClauseMarkers ?? []).ToArray(),
                ExpectedDifferences: checksDto?.ExpectedDifferences,
                RequiredDocNames: (checksDto?.RequiredDocNames ?? []).ToArray(),
                ConflictValues: (checksDto?.ConflictValues ?? []).ToArray(),
                MinConflicting: checksDto?.MinConflicting ?? 1,
                MinFindings: checksDto?.MinFindings ?? 3,
                RequireAllCited: checksDto?.RequireAllCited ?? false);

            if (checks.ExpectedDifferences is < 1)
                throw new InvalidDataException($"scenario '{id}' has an invalid expectedDifferences {checks.ExpectedDifferences}");
            if (checks.MinConflicting < 0)
                throw new InvalidDataException($"scenario '{id}' has an invalid minConflicting {checks.MinConflicting}");
            if (checks.MinFindings < 0)
                throw new InvalidDataException($"scenario '{id}' has an invalid minFindings {checks.MinFindings}");

            return new ScenarioCase(id, title, task, docs, planReply, stepReply, consolidatorReply, checks);
        }).ToArray();

        return new ScenarioSet(dto.Name ?? "scenarios", scenarios);
    }
}
