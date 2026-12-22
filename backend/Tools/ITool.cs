using System.Text.Json;

namespace RagLab.Tools;

/// <summary>
/// A tool the agent can invoke. Tools are read-only by contract: they must not
/// mutate the document store. <see cref="Parameters"/> is a JSON-schema-ish object
/// definition, ready for later LLM tool-calling wiring.
/// </summary>
public interface ITool
{
    string Name { get; }

    string Description { get; }

    JsonElement Parameters { get; }

    Task<ToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken = default);
}
