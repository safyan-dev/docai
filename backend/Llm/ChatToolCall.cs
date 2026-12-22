using System.Text.Json.Serialization;

namespace RagLab.Llm;

public sealed record ChatToolCall(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("type")] string Type = "function",
    [property: JsonPropertyName("function")] ChatFunctionCall? Function = null);

public sealed record ChatFunctionCall(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("arguments")] string Arguments);
