namespace RagLab.Orchestration;

/// <summary>
/// Lifecycle states of a plan's approval gate (FR-03).
/// Representation: a typed enum — Draft is the only start state, Approved and
/// Discarded are terminal; the legal edges are enforced by <see cref="PlanStateMachine"/>.
/// </summary>
public enum PlanApprovalState
{
    Draft,
    AwaitingApproval,
    Approved,
    Discarded,
}

/// <summary>
/// Local status holder for the approval feature (deliberately not a persistence record —
/// no database involvement; if another case defines its own record shape, the merge reconciles).
/// A record whose <c>RevisionOf</c> is set is a draft revision that carries the id of the
/// approved plan it descends from.
/// </summary>
public sealed record PlanApprovalRecord(
    string Id,
    PlanApprovalState State,
    PlanDocument Plan,
    string? RevisionOf = null,
    string? ApprovedBy = null,
    DateTimeOffset? ApprovedAtUtc = null,
    DateTimeOffset? DiscardedAtUtc = null);

/// <summary>Thrown when a state transition is not allowed by the machine's edge set.</summary>
public sealed class PlanTransitionException : Exception
{
    public PlanApprovalState From { get; }
    public PlanApprovalState To { get; }

    public PlanTransitionException(PlanApprovalState from, PlanApprovalState to, string? reason = null)
        : base(reason is null
            ? $"invalid plan transition {from} -> {to}"
            : $"invalid plan transition {from} -> {to}: {reason}")
    {
        From = from;
        To = to;
    }
}

/// <summary>Thrown when a plan cannot be approved because it does not validate cleanly.</summary>
public sealed class PlanApprovalValidationException : Exception
{
    public IReadOnlyList<PlanIssue> Issues { get; }

    public PlanApprovalValidationException(IReadOnlyList<PlanIssue> issues)
        : base($"plan cannot be approved; {issues.Count} validation issue(s): " +
               string.Join("; ", issues.Select(i => i.Message)))
    {
        Issues = issues;
    }
}

/// <summary>
/// Pure, deterministic, side-effect-free plan approval state machine (FR-03).
/// Legal transitions:
///   Draft -> AwaitingApproval (submit for review)
///   Draft -> Discarded (discard)
///   AwaitingApproval -> Approved (approve; requires PlanValidator to return zero issues)
///   AwaitingApproval -> Discarded (discard)
/// Approved and Discarded are terminal: no transitions out of either.
/// All methods are functions of their inputs — time is passed in, never read from the clock.
/// </summary>
public static class PlanStateMachine
{
    public static PlanApprovalRecord Create(string id, PlanDocument plan) =>
        new(Id: id, State: PlanApprovalState.Draft, Plan: plan);

    public static PlanApprovalRecord Submit(PlanApprovalRecord record, DateTimeOffset atUtc)
    {
        EnsureTransition(record.State, PlanApprovalState.AwaitingApproval);
        return record with { State = PlanApprovalState.AwaitingApproval };
    }

    public static PlanApprovalRecord Approve(PlanApprovalRecord record, string approvedBy, DateTimeOffset atUtc)
    {
        EnsureTransition(record.State, PlanApprovalState.Approved);

        var issues = PlanValidator.Validate(record.Plan);
        if (issues.Count > 0)
        {
            throw new PlanApprovalValidationException(issues);
        }

        return record with
        {
            State = PlanApprovalState.Approved,
            ApprovedBy = approvedBy,
            ApprovedAtUtc = atUtc,
        };
    }

    public static PlanApprovalRecord Discard(PlanApprovalRecord record, DateTimeOffset atUtc)
    {
        if (record.State is not (PlanApprovalState.Draft or PlanApprovalState.AwaitingApproval))
        {
            throw new PlanTransitionException(
                record.State, PlanApprovalState.Discarded,
                "only a draft or awaiting-approval plan can be discarded");
        }

        return record with { State = PlanApprovalState.Discarded, DiscardedAtUtc = atUtc };
    }

    /// <summary>
    /// Revisions are the only way to change an approved plan: the approved record stays
    /// untouched and a fresh Draft is returned, linked back to the approved origin via
    /// <see cref="PlanApprovalRecord.RevisionOf"/>. The new id is supplied by the caller
    /// so the machine stays deterministic (no id generation inside).
    /// </summary>
    public static PlanApprovalRecord Revise(PlanApprovalRecord approved, string newId)
    {
        if (approved.State is not PlanApprovalState.Approved)
        {
            throw new PlanTransitionException(
                approved.State, PlanApprovalState.Draft,
                "only an approved plan can be revised into a new draft");
        }

        return new PlanApprovalRecord(
            Id: newId,
            State: PlanApprovalState.Draft,
            Plan: approved.Plan,
            RevisionOf: approved.Id);
    }

    public static bool CanTransition(PlanApprovalState from, PlanApprovalState to) => (from, to) switch
    {
        (PlanApprovalState.Draft, PlanApprovalState.AwaitingApproval) => true,
        (PlanApprovalState.Draft, PlanApprovalState.Discarded) => true,
        (PlanApprovalState.AwaitingApproval, PlanApprovalState.Approved) => true,
        (PlanApprovalState.AwaitingApproval, PlanApprovalState.Discarded) => true,
        _ => false,
    };

    static void EnsureTransition(PlanApprovalState from, PlanApprovalState to)
    {
        if (!CanTransition(from, to))
        {
            throw new PlanTransitionException(from, to);
        }
    }
}

/// <summary>
/// Maps between the persisted plan status enum (T-13) and the approval state machine's
/// enum (T-12); the two are one to one by design.
/// </summary>
public static class PlanStatusMapper
{
    public static PlanApprovalRecord ToApprovalRecord(this PlanRecord record) => new(
        Id: record.Id,
        State: record.Status.ToApprovalState(),
        Plan: record.Plan,
        ApprovedBy: record.ApprovedBy,
        ApprovedAtUtc: record.ApprovedAtUtc);

    public static PlanApprovalState ToApprovalState(this PlanStatus status) => status switch
    {
        PlanStatus.Draft => PlanApprovalState.Draft,
        PlanStatus.AwaitingApproval => PlanApprovalState.AwaitingApproval,
        PlanStatus.Approved => PlanApprovalState.Approved,
        PlanStatus.Discarded => PlanApprovalState.Discarded,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static PlanStatus ToPlanStatus(this PlanApprovalState state) => state switch
    {
        PlanApprovalState.Draft => PlanStatus.Draft,
        PlanApprovalState.AwaitingApproval => PlanStatus.AwaitingApproval,
        PlanApprovalState.Approved => PlanStatus.Approved,
        PlanApprovalState.Discarded => PlanStatus.Discarded,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };
}
