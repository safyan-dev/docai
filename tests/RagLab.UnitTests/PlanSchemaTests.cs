using System.Text.Json;
using RagLab.Orchestration;
using Xunit;

namespace RagLab.UnitTests;

public class PlanSchemaTests
{
    static PlanStep Step(string id, PlanAgent agent, string instruction, IReadOnlyList<string>? DependsOn = null, IReadOnlyList<string>? Tools = null) =>
        new(Id: id, Agent: agent, Title: id, Instruction: instruction, DependsOn: DependsOn ?? [], Tools: Tools ?? []);

    static PlanDocument Plan(params PlanStep[] steps) =>
        PlanWith("answer the question", steps);

    static PlanDocument PlanWith(string goal, params PlanStep[] steps) =>
        new(Goal: goal, Steps: [.. steps],
            Deliverable: new PlanDeliverable("report title", "report"));

    [Fact]
    public void ValidPlan_SummarizeThenVerifyClaim_HasZeroIssues()
    {
        var plan = Plan(
            Step("s1", PlanAgent.Writer, "summarize the retrieved docs", Tools: ["summarize"]),
            Step("s2", PlanAgent.Verifier, "verify the claims in the summary", DependsOn: ["s1"], Tools: ["verify_claim"]));

        var issues = PlanValidator.Validate(plan);

        Assert.Empty(issues);
    }

    [Fact]
    public void UnknownToolName_TypedIssueWithStepIdAndTool()
    {
        var plan = Plan(Step("s1", PlanAgent.Writer, "do work", Tools: ["web_browse"]));

        var issues = PlanValidator.Validate(plan);

        var issue = Assert.Single(issues);
        Assert.Equal(PlanIssueCode.UnknownTool, issue.Code);
        Assert.Equal("s1", issue.StepId);
        Assert.Contains("web_browse", issue.Message);
    }

    [Fact]
    public void UnknownAgentName_TypedIssueWithStepId()
    {
        var plan = Plan(Step("s1", PlanAgent.Unknown, "do work"));

        var issues = PlanValidator.Validate(plan);

        var issue = Assert.Single(issues);
        Assert.Equal(PlanIssueCode.UnknownAgent, issue.Code);
        Assert.Equal("s1", issue.StepId);
    }

    [Fact]
    public void DanglingDependsOnReference_TypedIssueWithBothIds()
    {
        var plan = Plan(Step("s1", PlanAgent.Writer, "do work", DependsOn: ["ghost"]));

        var issues = PlanValidator.Validate(plan);

        var issue = Assert.Single(issues);
        Assert.Equal(PlanIssueCode.DanglingDependency, issue.Code);
        Assert.Equal("s1", issue.StepId);
        Assert.Contains("ghost", issue.Message);
    }

    [Fact]
    public void CircularDependency_TypedIssue()
    {
        var plan = Plan(
            Step("a", PlanAgent.Retriever, "search docs", DependsOn: ["b"]),
            Step("b", PlanAgent.Analyzer, "compare", DependsOn: ["a"]));

        var issues = PlanValidator.Validate(plan);

        Assert.Contains(issues, i => i.Code == PlanIssueCode.CircularDependency);
    }

    [Fact]
    public void SelfDependency_TypedIssue()
    {
        var plan = Plan(Step("s1", PlanAgent.Writer, "do work", DependsOn: ["s1"]));

        var issues = PlanValidator.Validate(plan);

        var issue = Assert.Single(issues);
        Assert.Equal(PlanIssueCode.SelfDependency, issue.Code);
        Assert.Equal("s1", issue.StepId);
    }

    [Fact]
    public void EmptyStepsList_TypedIssue()
    {
        var plan = Plan();

        var issues = PlanValidator.Validate(plan);

        var issue = Assert.Single(issues);
        Assert.Equal(PlanIssueCode.NoSteps, issue.Code);
        Assert.Contains("no steps", issue.Message);
    }

    [Fact]
    public void MissingGoal_TypedIssue()
    {
        var plan = PlanWith("", Step("s1", PlanAgent.Writer, "do work"));

        var issues = PlanValidator.Validate(plan);

        Assert.Contains(issues, i => i.Code == PlanIssueCode.MissingGoal);
    }

    [Fact]
    public void StepWithoutId_TypedIssue()
    {
        var plan = Plan(Step("", PlanAgent.Writer, "do work"));

        var issues = PlanValidator.Validate(plan);

        Assert.Contains(issues, i => i.Code == PlanIssueCode.MissingStepId);
    }

    [Fact]
    public void StepWithoutInstruction_TypedIssue()
    {
        var plan = Plan(Step("s1", PlanAgent.Writer, ""));

        var issues = PlanValidator.Validate(plan);

        var issue = Assert.Single(issues);
        Assert.Equal(PlanIssueCode.MissingInstruction, issue.Code);
        Assert.Equal("s1", issue.StepId);
    }

    [Fact]
    public void DuplicateStepIds_TypedIssue()
    {
        var plan = Plan(
            Step("s1", PlanAgent.Writer, "do work"),
            Step("s1", PlanAgent.Verifier, "do more work"));

        var issues = PlanValidator.Validate(plan);

        Assert.Contains(issues, i => i.Code == PlanIssueCode.DuplicateStepId);
    }

    [Fact]
    public void MoreThanTwelveSteps_TypedIssue()
    {
        var steps = Enumerable.Range(1, 13)
            .Select(n => Step($"s{n}", PlanAgent.Writer, $"do work {n}"))
            .ToArray();
        var plan = Plan(steps);

        var issues = PlanValidator.Validate(plan);

        Assert.Contains(issues, i => i.Code == PlanIssueCode.TooManySteps);
    }

    [Fact]
    public void IndependentStepsWithoutDependencies_AreValid()
    {
        var plan = Plan(
            Step("s1", PlanAgent.Retriever, "search docs", Tools: ["search_docs"]),
            Step("s2", PlanAgent.Analyzer, "read chunks", Tools: ["read_doc_chunk"]));

        var issues = PlanValidator.Validate(plan);

        Assert.Empty(issues);
    }

    [Fact]
    public void MaxAttemptsOutOfRange_TypedIssue()
    {
        var plan = new PlanDocument(
            Goal: "g", Steps: [Step("s1", PlanAgent.Writer, "do work") with { RetryPolicy = new RetryPolicy(MaxAttempts: 3) }],
            Deliverable: new PlanDeliverable("t", "report"));

        var issues = PlanValidator.Validate(plan);

        Assert.Contains(issues, i => i.Code == PlanIssueCode.InvalidMaxAttempts && i.StepId == "s1");
    }

    [Fact]
    public void MalformedJson_ReturnsTypedParseErrorWithPosition()
    {
        var result = PlanParser.Parse("{ goal: not json");

        Assert.Null(result.Document);
        Assert.NotNull(result.Error);
        Assert.NotEmpty(result.Error.Value.Summary);
        Assert.True(result.Error.Value.Line is >= 0);
        Assert.True(result.Error.Value.Position is >= 0);
    }

    [Fact]
    public void Parse_NonObjectJson_ReturnsTypedParseError()
    {
        var result = PlanParser.Parse("[1, 2, 3]");

        Assert.Null(result.Document);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void Parse_JsonWithUnknownAgentString_ParsesToUnknownAgent()
    {
        var result = PlanParser.Parse(
            """
            {"goal":"g","steps":[{"id":"s1","agent":"janitor","instruction":"do work"}]}
            """);

        Assert.NotNull(result.Document);
        Assert.Equal(PlanAgent.Unknown, result.Document!.Steps[0].Agent);
        Assert.Contains(PlanValidator.Validate(result.Document), i => i.Code == PlanIssueCode.UnknownAgent);
    }

    [Fact]
    public void RoundTrip_PreservesAllFieldsExactly()
    {
        var plan = new PlanDocument(
            Goal: "compare two documents",
            Steps:
            [
                new PlanStep(
                    Id: "s1", Agent: PlanAgent.Retriever, Title: "Find sources", Instruction: "search both docs",
                    DependsOn: [], InputScope: new PlanInputScope(["doc-a", "doc-b"], "col-1"),
                    Tools: ["search_docs", "read_doc_chunk"], RetryPolicy: new RetryPolicy(2, 1.5)),
                new PlanStep(
                    Id: "s2", Agent: PlanAgent.Writer, Title: "Summarize", Instruction: "summarize findings",
                    DependsOn: ["s1"], InputScope: null,
                    Tools: ["summarize"], RetryPolicy: new RetryPolicy()),
            ],
            Deliverable: new PlanDeliverable("Comparison", "report"));

        var json = PlanParser.Serialize(plan);
        var result = PlanParser.Parse(json);

        Assert.NotNull(result.Document);
        Assert.Null(result.Error);
        var restored = result.Document!;
        Assert.Equal(plan.Goal, restored.Goal);
        Assert.Equal(plan.Deliverable.Title, restored.Deliverable.Title);
        Assert.Equal(plan.Deliverable.Format, restored.Deliverable.Format);
        Assert.Equal(plan.Steps.Count, restored.Steps.Count);
        var a = plan.Steps[0];
        var b = restored.Steps[0];
        Assert.Equal(a.Id, b.Id);
        Assert.Equal(a.Agent, b.Agent);
        Assert.Equal(a.Title, b.Title);
        Assert.Equal(a.Instruction, b.Instruction);
        Assert.Equal(a.DependsOn, b.DependsOn);
        Assert.Equal(a.InputScope!.DocumentIds, b.InputScope!.DocumentIds);
        Assert.Equal(a.InputScope.CollectionId, b.InputScope.CollectionId);
        Assert.Equal(a.Tools, b.Tools);
        Assert.Equal(a.RetryPolicy.MaxAttempts, b.RetryPolicy.MaxAttempts);
        Assert.Equal(a.RetryPolicy.BackoffSeconds, b.RetryPolicy.BackoffSeconds);
        Assert.Equal(plan.Steps[1].DependsOn, restored.Steps[1].DependsOn);
        Assert.Null(restored.Steps[1].InputScope);
    }

    [Fact]
    public void SerializedJson_UsesCamelCasePropertyNames()
    {
        var plan = Plan(Step("s1", PlanAgent.Writer, "do work", DependsOn: ["s0"]));

        var json = PlanParser.Serialize(plan);

        Assert.Contains("\"goal\"", json);
        Assert.Contains("\"steps\"", json);
        Assert.Contains("\"dependsOn\"", json);
        Assert.Contains("\"deliverable\"", json);
        Assert.DoesNotContain("DependsOn", json, StringComparison.Ordinal);
    }
}
