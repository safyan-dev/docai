namespace RagLab.Tools;

/// <summary>Registration, lookup and allowlisted execution of tools, with call logging.</summary>
public interface IToolRegistry
{
    void Register(ITool tool);

    ITool? Get(string name);

    /// <summary>One log record per executed call, in call order.</summary>
    IReadOnlyList<ToolCallLogEntry> Log { get; }

    Task<ToolResult> ExecuteAsync(
        string toolName,
        ToolInvocation invocation,
        IReadOnlyCollection<string>? allowedTools = null,
        CancellationToken cancellationToken = default);
}
