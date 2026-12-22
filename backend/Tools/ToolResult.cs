namespace RagLab.Tools;

/// <summary>Stable error codes surfaced in <see cref="ToolResult"/> failures.</summary>
public static class ToolErrorCodes
{
    public const string UnknownTool = "unknown_tool";
    public const string PermissionDenied = "permission_denied";
    public const string InvalidArguments = "invalid_arguments";
    public const string NotFound = "not_found";
    public const string ToolFailure = "tool_failure";
}

public sealed record ToolError(string Code, string Message);

/// <summary>
/// Outcome of a tool invocation. <see cref="DurationMs"/> is measured by the
/// registry, never by the tool itself.
/// </summary>
public sealed record ToolResult(bool Success, string Content, ToolError? Error = null, int DurationMs = 0)
{
    public static ToolResult Ok(string content) => new(true, content);

    public static ToolResult Fail(string code, string message) => new(false, string.Empty, new ToolError(code, message));
}

/// <summary>
/// One registry log record per executed call — retrievable in memory and
/// structured enough to persist later.
/// </summary>
public sealed record ToolCallLogEntry(
    string ToolName,
    string InvokedBy,
    bool Success,
    int DurationMs,
    int ResultSize,
    string? ErrorCode = null,
    DateTimeOffset TimestampUtc = default);
