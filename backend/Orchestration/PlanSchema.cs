using System.Text.Json;
using System.Text.Json.Serialization;

namespace RagLab.Orchestration;

public static class PlanToolCatalog
{
    public static readonly IReadOnlySet<string> ToolNames = new HashSet<string>
    {
        "search_docs",
        "read_doc_chunk",
        "compare",
        "summarize",
        "verify_claim",
    };
}

[JsonConverter(typeof(PlanAgentJsonConverter))]
public enum PlanAgent
{
    Unknown = 0,
    Retriever,
    Analyzer,
    Writer,
    Verifier,
}

public sealed class PlanAgentJsonConverter : JsonConverter<PlanAgent>
{
    public override PlanAgent Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (text is not null &&
                Enum.TryParse(text, ignoreCase: true, out PlanAgent agent) &&
                agent != PlanAgent.Unknown)
            {
                return agent;
            }
        }
        return PlanAgent.Unknown;
    }

    public override void Write(Utf8JsonWriter writer, PlanAgent value, JsonSerializerOptions options) =>
        writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));
}

public sealed record PlanDocument(
    string Goal = "",
    List<PlanStep>? Steps = null,
    PlanDeliverable? Deliverable = null);

public sealed record PlanStep(
    string Id = "",
    PlanAgent Agent = PlanAgent.Unknown,
    string Title = "",
    string Instruction = "",
    IReadOnlyList<string>? DependsOn = null,
    PlanInputScope? InputScope = null,
    IReadOnlyList<string>? Tools = null,
    RetryPolicy? RetryPolicy = null);

public sealed record PlanDeliverable(string Title = "", string Format = "report");

public sealed record PlanInputScope(
    IReadOnlyList<string>? DocumentIds = null,
    string? CollectionId = null);

public sealed record RetryPolicy(int MaxAttempts = 1, double BackoffSeconds = 0);

public enum PlanIssueCode
{
    MissingGoal,
    NoSteps,
    TooManySteps,
    MissingStepId,
    DuplicateStepId,
    MissingInstruction,
    UnknownAgent,
    UnknownTool,
    DanglingDependency,
    SelfDependency,
    CircularDependency,
    InvalidMaxAttempts,
}

public sealed record PlanIssue(PlanIssueCode Code, string Message, string? StepId = null);

public readonly record struct PlanParseError(string Summary, int? Line, int? Position);

public sealed record PlanParseResult(PlanDocument? Document, PlanParseError? Error)
{
    public static PlanParseResult Success(PlanDocument document) => new(document, null);
    public static PlanParseResult Failure(PlanParseError error) => new(null, error);
}

public static class PlanParser
{
    static readonly JsonSerializerOptions WireOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static PlanParseResult Parse(string json)
    {
        try
        {
            var document = JsonSerializer.Deserialize<PlanDocument>(json, WireOptions);
            if (document is null)
            {
                return PlanParseResult.Failure(new PlanParseError("plan JSON is null", 1, 1));
            }
            return PlanParseResult.Success(document);
        }
        catch (JsonException ex)
        {
            return PlanParseResult.Failure(new PlanParseError(
                ex.Message, (int?)ex.LineNumber, (int?)ex.BytePositionInLine));
        }
    }

    public static string Serialize(PlanDocument plan) =>
        JsonSerializer.Serialize(plan, WireOptions);
}

public static class PlanValidator
{
    public const int MaxSteps = 12;

    public static IReadOnlyList<PlanIssue> Validate(PlanDocument? plan)
    {
        var issues = new List<PlanIssue>();
        if (plan is null)
        {
            issues.Add(new PlanIssue(PlanIssueCode.MissingGoal, "plan document is missing"));
            return issues;
        }

        if (string.IsNullOrWhiteSpace(plan.Goal))
        {
            issues.Add(new PlanIssue(PlanIssueCode.MissingGoal, "plan has no goal"));
        }

        var steps = plan.Steps ?? [];
        if (steps.Count == 0)
        {
            issues.Add(new PlanIssue(PlanIssueCode.NoSteps, "plan has no steps"));
        }
        if (steps.Count > MaxSteps)
        {
            issues.Add(new PlanIssue(PlanIssueCode.TooManySteps,
                $"plan has {steps.Count} steps; the MVP bound is {MaxSteps}"));
        }

        var ids = new HashSet<string>(steps
            .Select(step => step.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id)));

        var seenIds = new HashSet<string>();
        foreach (var step in steps)
        {
            var id = step.Id;
            if (string.IsNullOrWhiteSpace(id))
            {
                issues.Add(new PlanIssue(PlanIssueCode.MissingStepId, "step is missing an id"));
            }
            else if (!seenIds.Add(id))
            {
                issues.Add(new PlanIssue(PlanIssueCode.DuplicateStepId, $"duplicate step id '{id}'", id));
            }

            if (string.IsNullOrWhiteSpace(step.Instruction))
            {
                issues.Add(new PlanIssue(PlanIssueCode.MissingInstruction,
                    $"step '{id}' has no instruction", id));
            }

            if (step.Agent == PlanAgent.Unknown)
            {
                issues.Add(new PlanIssue(PlanIssueCode.UnknownAgent,
                    $"step '{id}' uses an unknown agent", id));
            }

            foreach (var tool in step.Tools ?? [])
            {
                if (!PlanToolCatalog.ToolNames.Contains(tool))
                {
                    issues.Add(new PlanIssue(PlanIssueCode.UnknownTool,
                        $"step '{id}' uses unknown tool '{tool}'", id));
                }
            }

            foreach (var dependency in step.DependsOn ?? [])
            {
                if (dependency == id)
                {
                    issues.Add(new PlanIssue(PlanIssueCode.SelfDependency,
                        $"step '{id}' depends on itself", id));
                }
                else if (!ids.Contains(dependency))
                {
                    issues.Add(new PlanIssue(PlanIssueCode.DanglingDependency,
                        $"step '{id}' depends on unknown step '{dependency}'", id));
                }
            }

            var maxAttempts = (step.RetryPolicy ?? new RetryPolicy()).MaxAttempts;
            if (maxAttempts is < 1 or > 2)
            {
                issues.Add(new PlanIssue(PlanIssueCode.InvalidMaxAttempts,
                    $"step '{id}' has maxAttempts {maxAttempts}; allowed range is 1..2", id));
            }
        }

        var cycle = FindCycle(steps, ids);
        if (cycle is not null)
        {
            issues.Add(new PlanIssue(PlanIssueCode.CircularDependency,
                $"circular dependency: {string.Join(" -> ", cycle)}", cycle[0]));
        }

        return issues;
    }

    static List<string>? FindCycle(List<PlanStep> steps, HashSet<string> ids)
    {
        var graph = new Dictionary<string, List<string>>();
        foreach (var step in steps)
        {
            if (string.IsNullOrWhiteSpace(step.Id)) continue;
            graph[step.Id] = [.. (step.DependsOn ?? [])
                .Where(dependency =>
                    !string.IsNullOrWhiteSpace(dependency) &&
                    dependency != step.Id &&
                    ids.Contains(dependency))
                .Distinct()];
        }

        var state = new Dictionary<string, int>();
        var path = new List<string>();
        foreach (var id in graph.Keys)
        {
            if (state.ContainsKey(id)) continue;
            if (Visit(id, graph, state, path)) return path;
        }
        return null;
    }

    static bool Visit(
        string id,
        Dictionary<string, List<string>> graph,
        Dictionary<string, int> state,
        List<string> path)
    {
        state[id] = 1;
        path.Add(id);
        foreach (var dependency in graph[id])
        {
            if (!state.TryGetValue(dependency, out var dependencyState))
            {
                if (Visit(dependency, graph, state, path)) return true;
            }
            else if (dependencyState == 1)
            {
                var start = path.IndexOf(dependency);
                path.Add(dependency);
                path.RemoveRange(0, start);
                return true;
            }
        }
        path.RemoveAt(path.Count - 1);
        state[id] = 2;
        return false;
    }
}
