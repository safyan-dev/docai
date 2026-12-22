using System.Text;
using RagLab.Llm;

namespace RagLab.Orchestration;

public enum PlannerFailureKind
{
    Parse,
    Validation,
    NoApplicableDocuments,
}

/// <summary>Typed planner failure: parse errors, validation issues, or no applicable documents. Never surfaces as an unhandled 500.</summary>
public sealed class PlannerException : Exception
{
    public PlannerFailureKind Kind { get; }

    public IReadOnlyList<PlanIssue> Issues { get; }

    public PlanParseError? ParseError { get; }

    public PlannerException(PlannerFailureKind kind, string message,
        IReadOnlyList<PlanIssue>? issues = null, PlanParseError? parseError = null)
        : base(message)
    {
        Kind = kind;
        Issues = issues ?? [];
        ParseError = parseError;
    }
}

public interface IPlanner
{
    /// <summary>Plans an NL task against the selected documents and returns a validated plan.</summary>
    Task<PlanDocument> CreatePlanAsync(
        string task,
        IReadOnlyList<string>? documentIds,
        CancellationToken cancellationToken = default);
}

public sealed class Planner(IChatClient chatClient) : IPlanner
{
    public async Task<PlanDocument> CreatePlanAsync(
        string task,
        IReadOnlyList<string>? documentIds,
        CancellationToken cancellationToken = default)
    {
        if (documentIds is null or { Count: 0 })
        {
            throw new PlannerException(
                PlannerFailureKind.NoApplicableDocuments,
                "no applicable documents for the task; provide at least one document id");
        }

        var messages = new List<ChatMessage>
        {
            new("system", BuildSystemPrompt()),
            new("user", BuildUserPrompt(task, documentIds)),
        };

        var completion = await chatClient.CompleteAsync(messages, tools: null, jsonMode: true, cancellationToken);

        var parse = PlanParser.Parse(completion.Content);
        if (parse.Error is not null || parse.Document is null)
        {
            throw new PlannerException(
                PlannerFailureKind.Parse,
                $"planner output could not be parsed as plan JSON: {parse.Error?.Summary ?? "empty response"}",
                parseError: parse.Error);
        }

        var issues = PlanValidator.Validate(parse.Document);
        if (issues.Count > 0)
        {
            throw new PlannerException(
                PlannerFailureKind.Validation,
                "planner output failed validation: " + Describe(issues),
                issues);
        }

        return parse.Document;
    }

    static string Describe(IReadOnlyList<PlanIssue> issues) =>
        string.Join("; ", issues.Select(issue => $"{issue.Code}: {issue.Message}"));

    static string BuildSystemPrompt()
    {
        var builder = new StringBuilder();
        builder.AppendLine("You are a task planner. Reply with STRICT JSON only (no prose, no markdown fences).");
        builder.AppendLine("The JSON must match this schema:");
        builder.AppendLine("{ \"goal\": string, \"steps\": [ { \"id\": string, \"agent\": string, \"title\": string, \"instruction\": string, \"dependsOn\": string[], \"tools\": string[] } ], \"deliverable\": { \"title\": string, \"format\": \"report\" } }");
        builder.AppendLine("Each step's \"agent\" MUST be one of: retriever, analyzer, writer, verifier.");
        builder.AppendLine("Each step's \"tools\" entries MUST be from this fixed catalog only: "
            + string.Join(", ", PlanToolCatalog.ToolNames));
        builder.AppendLine("\"dependsOn\" may only reference ids of other steps in the plan (no cycles, no self-dependencies).");
        builder.AppendLine("Rules: every step needs a unique non-empty id and a non-empty instruction; at most 12 steps; retryPolicy maxAttempts is at most 2.");
        builder.AppendLine("The first step should retrieve context with the search_docs tool when documents are given.");
        return builder.ToString();
    }

    static string BuildUserPrompt(string task, IReadOnlyList<string> documentIds) =>
        $"""
        Task: {task}
        Selected documents: {string.Join(", ", documentIds)}
        Produce the JSON plan for this task against these documents only.
        """;
}
