using RagLab.Orchestration;
using Xunit;

namespace RagLab.UnitTests;

public class PlanApprovalTests
{
    static readonly DateTimeOffset At = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    static PlanStep Step(string id, PlanAgent agent, string instruction, IReadOnlyList<string>? DependsOn = null, IReadOnlyList<string>? Tools = null) =>
        new(Id: id, Agent: agent, Title: id, Instruction: instruction, DependsOn: DependsOn ?? [], Tools: Tools ?? []);

    static PlanDocument Plan(params PlanStep[] steps) =>
        new(Goal: "answer the question", Steps: [.. steps],
            Deliverable: new PlanDeliverable("report title", "report"));

    static PlanDocument ValidPlan() => Plan(
        Step("s1", PlanAgent.Writer, "summarize the retrieved docs", Tools: ["summarize"]),
        Step("s2", PlanAgent.Verifier, "verify the claims in the summary", DependsOn: ["s1"], Tools: ["verify_claim"]));

    static PlanDocument InvalidPlan() => Plan(
        Step("s1", PlanAgent.Writer, "do work", Tools: ["web_browse"]));

    [Fact]
    public void Create_StartsInDraftState()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());

        Assert.Equal(PlanApprovalState.Draft, record.State);
        Assert.Equal("plan-1", record.Id);
        Assert.Null(record.ApprovedBy);
        Assert.Null(record.ApprovedAtUtc);
        Assert.Null(record.RevisionOf);
    }

    [Fact]
    public void HappyPath_CreateSubmitApprove_EndsApprovedWithApprovalMetadata()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());

        record = PlanStateMachine.Submit(record, At);
        Assert.Equal(PlanApprovalState.AwaitingApproval, record.State);

        record = PlanStateMachine.Approve(record, "reviewer-1", At);
        Assert.Equal(PlanApprovalState.Approved, record.State);
        Assert.Equal("reviewer-1", record.ApprovedBy);
        Assert.Equal(At, record.ApprovedAtUtc);
    }

    [Fact]
    public void Approve_PlanWithValidationIssue_TypedErrorListingIssues()
    {
        var record = PlanStateMachine.Create("plan-1", InvalidPlan());
        record = PlanStateMachine.Submit(record, At);

        var ex = Assert.Throws<PlanApprovalValidationException>(
            () => PlanStateMachine.Approve(record, "reviewer-1", At));

        Assert.NotEmpty(ex.Issues);
        Assert.Contains(ex.Issues, i => i.Code == PlanIssueCode.UnknownTool);
        Assert.Contains(ex.Issues, i => i.StepId == "s1");
    }

    [Fact]
    public void Approve_DirectlyFromDraft_TypedTransitionError()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());

        var ex = Assert.Throws<PlanTransitionException>(
            () => PlanStateMachine.Approve(record, "reviewer-1", At));

        Assert.Equal(PlanApprovalState.Draft, ex.From);
        Assert.Equal(PlanApprovalState.Approved, ex.To);
    }

    [Fact]
    public void Approve_DoubleApproval_TypedTransitionError()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());
        record = PlanStateMachine.Submit(record, At);
        record = PlanStateMachine.Approve(record, "reviewer-1", At);

        var ex = Assert.Throws<PlanTransitionException>(
            () => PlanStateMachine.Approve(record, "reviewer-2", At));

        Assert.Equal(PlanApprovalState.Approved, ex.From);
        Assert.Equal(PlanApprovalState.Approved, ex.To);
    }

    [Fact]
    public void Approved_IsTerminal_AllTransitionsRejected()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());
        record = PlanStateMachine.Submit(record, At);
        record = PlanStateMachine.Approve(record, "reviewer-1", At);

        Assert.Throws<PlanTransitionException>(() => PlanStateMachine.Submit(record, At));
        Assert.Throws<PlanTransitionException>(() => PlanStateMachine.Discard(record, At));
        Assert.Throws<PlanTransitionException>(() => PlanStateMachine.Approve(record, "reviewer-2", At));

        foreach (PlanApprovalState to in Enum.GetValues<PlanApprovalState>())
        {
            Assert.False(PlanStateMachine.CanTransition(PlanApprovalState.Approved, to));
        }
    }

    [Fact]
    public void Discarded_IsTerminal_AllTransitionsRejected()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());
        record = PlanStateMachine.Discard(record, At);

        Assert.Throws<PlanTransitionException>(() => PlanStateMachine.Submit(record, At));
        Assert.Throws<PlanTransitionException>(() => PlanStateMachine.Discard(record, At));
        Assert.Throws<PlanTransitionException>(() => PlanStateMachine.Approve(record, "reviewer-1", At));

        foreach (PlanApprovalState to in Enum.GetValues<PlanApprovalState>())
        {
            Assert.False(PlanStateMachine.CanTransition(PlanApprovalState.Discarded, to));
        }
    }

    [Fact]
    public void Discard_FromDraft_SucceedsAndRecordsWhen()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());

        record = PlanStateMachine.Discard(record, At);

        Assert.Equal(PlanApprovalState.Discarded, record.State);
        Assert.Equal(At, record.DiscardedAtUtc);
    }

    [Fact]
    public void Discard_FromAwaitingApproval_Succeeds()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());
        record = PlanStateMachine.Submit(record, At);

        record = PlanStateMachine.Discard(record, At);

        Assert.Equal(PlanApprovalState.Discarded, record.State);
    }

    [Fact]
    public void Submit_FromApproved_TypedTransitionError()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());
        record = PlanStateMachine.Submit(record, At);
        record = PlanStateMachine.Approve(record, "reviewer-1", At);

        var ex = Assert.Throws<PlanTransitionException>(
            () => PlanStateMachine.Submit(record, At));

        Assert.Equal(PlanApprovalState.Approved, ex.From);
        Assert.Equal(PlanApprovalState.AwaitingApproval, ex.To);
    }

    [Fact]
    public void CanTransition_OnlyDocumentedEdgesAreAllowed()
    {
        Assert.True(PlanStateMachine.CanTransition(PlanApprovalState.Draft, PlanApprovalState.AwaitingApproval));
        Assert.True(PlanStateMachine.CanTransition(PlanApprovalState.Draft, PlanApprovalState.Discarded));
        Assert.True(PlanStateMachine.CanTransition(PlanApprovalState.AwaitingApproval, PlanApprovalState.Approved));
        Assert.True(PlanStateMachine.CanTransition(PlanApprovalState.AwaitingApproval, PlanApprovalState.Discarded));

        Assert.False(PlanStateMachine.CanTransition(PlanApprovalState.Draft, PlanApprovalState.Approved));
        Assert.False(PlanStateMachine.CanTransition(PlanApprovalState.AwaitingApproval, PlanApprovalState.Draft));
        Assert.False(PlanStateMachine.CanTransition(PlanApprovalState.Discarded, PlanApprovalState.Draft));
        Assert.False(PlanStateMachine.CanTransition(PlanApprovalState.Discarded, PlanApprovalState.AwaitingApproval));
    }

    [Fact]
    public void Revise_ApprovedPlan_ReturnsFreshDraftLinkedToOrigin()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());
        record = PlanStateMachine.Submit(record, At);
        record = PlanStateMachine.Approve(record, "reviewer-1", At);

        var revision = PlanStateMachine.Revise(record, "plan-2");

        Assert.Equal(PlanApprovalState.Draft, revision.State);
        Assert.Equal("plan-2", revision.Id);
        Assert.Equal("plan-1", revision.RevisionOf);
        Assert.Null(revision.ApprovedBy);
        Assert.Null(revision.ApprovedAtUtc);
        Assert.Equal(record.Plan, revision.Plan);
    }

    [Fact]
    public void Revise_ApprovedPlan_OriginalApprovedRecordUnchanged()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());
        record = PlanStateMachine.Submit(record, At);
        record = PlanStateMachine.Approve(record, "reviewer-1", At);

        _ = PlanStateMachine.Revise(record, "plan-2");

        Assert.Equal(PlanApprovalState.Approved, record.State);
        Assert.Equal("reviewer-1", record.ApprovedBy);
        Assert.Equal(At, record.ApprovedAtUtc);
        Assert.Null(record.RevisionOf);
    }

    [Fact]
    public void Revise_NotApproved_TypedTransitionError()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());

        var ex = Assert.Throws<PlanTransitionException>(
            () => PlanStateMachine.Revise(record, "plan-2"));

        Assert.Equal(PlanApprovalState.Draft, ex.From);
        Assert.Equal(PlanApprovalState.Draft, ex.To);
    }

    [Fact]
    public void TransitionMethods_AreSideEffectFree()
    {
        var record = PlanStateMachine.Create("plan-1", ValidPlan());
        var before = record;

        var submitted = PlanStateMachine.Submit(record, At);
        var discarded = PlanStateMachine.Discard(record, At);

        Assert.Equal(PlanApprovalState.Draft, record.State);
        Assert.Equal(before, record);
        Assert.Equal(PlanApprovalState.AwaitingApproval, submitted.State);
        Assert.Equal(PlanApprovalState.Discarded, discarded.State);
    }
}
