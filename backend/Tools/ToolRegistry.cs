using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace RagLab.Tools;

/// <summary>
/// In-memory tool registry: resolves tools by name, enforces a per-caller
/// allowlist, logs every executed call, and converts failures (unknown tool,
/// denied tool, thrown exceptions) into structured <see cref="ToolResult"/>
/// errors instead of raw exceptions.
/// </summary>
public sealed class ToolRegistry : IToolRegistry
{
    readonly ConcurrentDictionary<string, ITool> tools = new(StringComparer.Ordinal);
    readonly ConcurrentQueue<ToolCallLogEntry> log = new();
    readonly ILogger? logger;

    public ToolRegistry(IEnumerable<ITool>? tools = null, ILogger? logger = null)
    {
        this.logger = logger;
        if (tools is not null)
            foreach (var tool in tools)
                Register(tool);
    }

    public void Register(ITool tool) => tools[tool.Name] = tool;

    public ITool? Get(string name) => tools.TryGetValue(name, out var tool) ? tool : null;

    public IReadOnlyList<ToolCallLogEntry> Log => log.ToList();

    public async Task<ToolResult> ExecuteAsync(
        string toolName,
        ToolInvocation invocation,
        IReadOnlyCollection<string>? allowedTools = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        ToolResult result;

        var tool = Get(toolName);
        if (tool is null)
        {
            result = ToolResult.Fail(ToolErrorCodes.UnknownTool, $"Unknown tool '{toolName}'.");
        }
        else if (allowedTools is not null && !allowedTools.Contains(toolName))
        {
            result = ToolResult.Fail(
                ToolErrorCodes.PermissionDenied,
                $"Tool '{toolName}' is not allowed for caller '{invocation.InvokedBy}'.");
        }
        else
        {
            try
            {
                result = await tool.ExecuteAsync(invocation, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                result = ToolResult.Fail(
                    ToolErrorCodes.ToolFailure,
                    $"Tool '{toolName}' failed: {exception.Message}");
            }
        }

        stopwatch.Stop();
        var completed = result with { DurationMs = (int)stopwatch.ElapsedMilliseconds };
        var entry = new ToolCallLogEntry(
            toolName,
            invocation.InvokedBy,
            completed.Success,
            completed.DurationMs,
            completed.Success ? completed.Content.Length : 0,
            completed.Error?.Code,
            DateTimeOffset.UtcNow);
        log.Enqueue(entry);

        logger?.LogInformation(
            "Tool {ToolName} invoked by {InvokedBy}: success={Success} duration={DurationMs}ms resultSize={ResultSize} errorCode={ErrorCode}",
            entry.ToolName, entry.InvokedBy, entry.Success, entry.DurationMs, entry.ResultSize, entry.ErrorCode ?? "-");

        return completed;
    }
}
