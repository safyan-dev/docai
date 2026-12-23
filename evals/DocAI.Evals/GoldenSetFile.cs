using System.Text.Json;

namespace DocAI.Evals;

/// <summary>Loads and validates a golden-set JSON file.</summary>
public static class GoldenSetFile
{
    sealed record GoldenSetDto(string? Name, string? DocFile, string[]? RefusalKeywords, List<GoldenCaseDto>? Cases);

    sealed record GoldenCaseDto(
        string? Id,
        string? Question,
        string? Type,
        List<string>? ExpectedAnswerContains,
        List<GoldenChunkRefDto>? ExpectedSourceChunks);

    sealed record GoldenChunkRefDto(string? Doc, int? ChunkIndex, List<string>? Keywords);

    public static GoldenSet Load(string path)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
        GoldenSetDto dto;
        try
        {
            dto = JsonSerializer.Deserialize<GoldenSetDto>(File.ReadAllText(path), options)
                  ?? throw new InvalidDataException($"golden set '{path}' is not valid JSON");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"golden set '{path}' is not valid JSON: {exception.Message}");
        }

        if (string.IsNullOrWhiteSpace(dto.DocFile))
            throw new InvalidDataException("golden set is missing 'docFile'");
        if (dto.Cases is not { Count: > 0 })
            throw new InvalidDataException("golden set must contain at least one case");

        var refusalKeywords = dto.RefusalKeywords is { Length: > 0 }
            ? dto.RefusalKeywords.ToArray()
            : EvalDefaults.RefusalKeywords;

        var cases = dto.Cases.Select(caseDto =>
        {
            var id = caseDto.Id ?? throw new InvalidDataException("golden case is missing 'id'");
            var question = caseDto.Question ?? throw new InvalidDataException($"case '{id}' is missing 'question'");
            if (string.IsNullOrWhiteSpace(question))
                throw new InvalidDataException($"case '{id}' has an empty question");

            var type = caseDto.Type switch
            {
                "answerable" or "no-answer" => caseDto.Type,
                _ => throw new InvalidDataException($"case '{id}' has unknown type '{caseDto.Type}'"),
            };

            var refs = (caseDto.ExpectedSourceChunks ?? []).Select(chunkRef =>
            {
                var keywords = (chunkRef.Keywords ?? []).ToArray();
                if (chunkRef.ChunkIndex is null && keywords.Length == 0)
                    throw new InvalidDataException($"case '{id}' has an expected chunk with neither chunkIndex nor keywords");
                return new GoldenChunkRef(chunkRef.Doc, chunkRef.ChunkIndex, keywords);
            }).ToArray();

            if (type == "answerable" && refs.Length == 0)
                throw new InvalidDataException($"answerable case '{id}' must declare at least one expectedSourceChunks entry");
            if (type == "no-answer" && refs.Length > 0)
                throw new InvalidDataException($"no-answer case '{id}' must not declare expectedSourceChunks");

            return new GoldenCase(
                id,
                question,
                type,
                (caseDto.ExpectedAnswerContains ?? []).ToArray(),
                refs);
        }).ToArray();

        return new GoldenSet(dto.Name ?? "golden", dto.DocFile, refusalKeywords, cases);
    }
}
