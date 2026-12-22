using System.Text.Json;

namespace RagLab.Tools;

/// <summary>
/// A single tool invocation: JSON arguments, the agent/step id that invoked it,
/// and optional context such as a document-id scope.
/// </summary>
public sealed record ToolInvocation(
    JsonElement Arguments,
    string InvokedBy,
    IReadOnlyCollection<string>? DocumentScope = null)
{
    public static JsonElement EmptyArguments { get; } = JsonSerializer.SerializeToElement(new { });
}
