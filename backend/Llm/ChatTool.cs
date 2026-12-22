using System.Text.Json;
using System.Text.Json.Serialization;

namespace RagLab.Llm;

public sealed record ChatTool(
    [property: JsonPropertyName("type")] string Type = "function",
    [property: JsonPropertyName("function")] ChatToolDefinition? Function = null);

public sealed record ChatToolDefinition(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("parameters")] JsonElement? Parameters = null);
