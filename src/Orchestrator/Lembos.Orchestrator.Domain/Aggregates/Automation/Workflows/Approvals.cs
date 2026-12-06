using Lembos.Core.Authorization;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>How many distinct people from <paramref name="Scope"/> have to agree to the work for one policy.</summary>
/// <param name="PolicyName">The policy's name when it asked, so the step names the policy without loading it.</param>
public sealed record ApprovalRequirement(Guid PolicyId, string PolicyName, int Required, ApproverScope Scope)
{
    /// <summary>
    /// What a set of policy verdicts asks for, one requirement per policy (ADR006). Two policies that ask for people
    /// are two requirements, even where the same people could meet both.
    /// </summary>
    public static IReadOnlyList<ApprovalRequirement> From(IEnumerable<PolicyEvaluation> verdicts) =>
    [
        .. verdicts
            .Where(verdict => verdict.RequiresApproval)
            .GroupBy(verdict => verdict.PolicyId)
            .Select(asked => asked.MaxBy(verdict => verdict.RequiredApprovals)!)
            .OrderBy(verdict => verdict.PolicyName, StringComparer.Ordinal)
            .Select(verdict => new ApprovalRequirement(
                verdict.PolicyId,
                verdict.PolicyName,
                verdict.RequiredApprovals,
                verdict.ApproverScope ?? ApproverScope.OwningGroupAndAbove))
    ];
}

/// <summary>One policy's requirement at a policy step, with how many of the people it asks for have agreed.</summary>
public sealed record ApprovalOwed(Guid PolicyId, string PolicyName, ApproverScope Scope, int Required, int Collected)
{
    public int Outstanding => Math.Max(0, Required - Collected);

    public bool IsMet => Outstanding == 0;
}

/// <summary>A policy that stopped gating work while a step waited for the people it asked for.</summary>
/// <param name="Because">
/// Why, read after the policy's name: "was suspended: under review" or "was archived: replaced", with the reason given.
/// </param>
public sealed record ReleasedPolicy(Guid PolicyId, string PolicyName, string Because);

/// <summary>One person agreeing to the work for one policy at a policy step.</summary>
public sealed record StepApproval(Guid PolicyId, Guid ApprovedById, DateTimeOffset ApprovedAt, string? Comment);

/// <summary>
/// What a policy step asked people for and collected: who has to agree for each policy, who did, and who said no
/// (ADR006).
/// </summary>
/// <remarks>
/// It is kept in the report of the policy step that asked. A reader sees who the step waits for beside the rules that
/// asked, and the step is approved or rejected from its own report without asking policy again.
/// </remarks>
/// <param name="RejectedById">Who said no; null while nobody has.</param>
/// <param name="RejectedFor">The policy they said no for.</param>
/// <param name="Released">
/// The policies that asked and have since been suspended or archived. They ask for nobody any more, and are kept so the
/// step still says that they asked.
/// </param>
public sealed record PolicyApprovals(
    IReadOnlyList<ApprovalRequirement> Requirements,
    IReadOnlyList<StepApproval> Approvals,
    Guid? RejectedById = null,
    string? RejectedBecause = null,
    Guid? RejectedFor = null,
    IReadOnlyList<ReleasedPolicy>? Released = null)
{
    /// <summary>Per policy that still asks, how many people it asks for and how many have agreed to it.</summary>
    public IReadOnlyList<ApprovalOwed> Owed =>
    [
        .. Requirements.Where(requirement => !IsReleased(requirement.PolicyId)).Select(requirement => new ApprovalOwed(
            requirement.PolicyId,
            requirement.PolicyName,
            requirement.Scope,
            requirement.Required,
            Approvals.Count(approval => approval.PolicyId == requirement.PolicyId)))
    ];

    public bool IsMet => Owed.All(owed => owed.IsMet);

    /// <summary>What it waits for, in a sentence a person reads on the step.</summary>
    public string WaitingOn =>
        "Waiting for "
        + string.Join(
            " and ",
            Owed.Where(owed => !owed.IsMet).Select(owed =>
                $"{owed.Outstanding} {(owed.Outstanding == 1 ? "approver" : "approvers")} for {owed.PolicyName}"))
        + ".";

    /// <summary>
    /// Why <paramref name="userId"/>, standing at <paramref name="standing"/> toward the work's owner, cannot agree for
    /// <paramref name="policyId"/> now; null when they can. The caller checks that they hold the approve permission.
    /// </summary>
    /// <param name="requestedById">Who asked for the work. They never approve it, so a second person must.</param>
    public string? RefusalFor(Guid policyId, Guid userId, OwnerStanding standing, Guid? requestedById)
    {
        if (RefusalOfActing(policyId, userId, standing, requestedById, "approve") is { } refusal)
            return refusal;

        var owed = Owed.Single(owed => owed.PolicyId == policyId);

        if (Approvals.Any(approval => approval.PolicyId == policyId && approval.ApprovedById == userId))
            return $"You have already approved this for {owed.PolicyName}.";

        return owed.IsMet ? $"{owed.PolicyName} has every approval it asks for." : null;
    }

    /// <summary>
    /// Why <paramref name="userId"/> cannot say no for <paramref name="policyId"/>; null when they can. Whoever may
    /// agree for a policy may refuse for it, as may somebody who agreed and changed their mind.
    /// </summary>
    public string? RejectionRefusalFor(Guid policyId, Guid userId, OwnerStanding standing, Guid? requestedById) =>
        RefusalOfActing(policyId, userId, standing, requestedById, "reject");

    /// <param name="act">What the person asks to do, as a refusal says it: "approve" or "reject".</param>
    private string? RefusalOfActing(Guid policyId, Guid userId, OwnerStanding standing, Guid? requestedById, string act)
    {
        if (userId == Guid.Empty)
            return "An approver is required.";
        if (userId == requestedById)
            return $"The person who asked for this work cannot {act} it. They may cancel it instead.";

        if (Requirements.FirstOrDefault(requirement => requirement.PolicyId == policyId) is not { } requirement)
            return "That policy does not ask anybody to agree to this work.";
        if (Released?.FirstOrDefault(released => released.PolicyId == policyId) is { } released)
            return $"{released.PolicyName} no longer asks anybody to agree to this work: it {released.Because}";

        return requirement.Scope.Admits(standing)
            ? null
            : $"Only members of {requirement.Scope.Groups()} may {act} this for {requirement.PolicyName}.";
    }

    /// <summary>
    /// Why the approvals still owed cannot all be given by <paramref name="people"/>, the people holding the approve
    /// permission near the work, with where each stands toward its owner; null where enough of them may give them. The
    /// person who asked for the work never counts, nor anybody who already agreed for that policy.
    /// </summary>
    /// <remarks>
    /// The step shows this as it starts to wait. Otherwise work that nobody may approve waits for ever and only reads
    /// as waiting.
    /// </remarks>
    public string? ShortfallAmong(IEnumerable<(Guid UserId, OwnerStanding Standing)> people, Guid? requestedById)
    {
        ArgumentNullException.ThrowIfNull(people);

        var near = people.ToList();

        var shortOf = Owed
            .Where(owed => !owed.IsMet)
            .Select(owed => (Owed: owed, Able: near.Count(person =>
                RefusalFor(owed.PolicyId, person.UserId, person.Standing, requestedById) is null)))
            .Where(entry => entry.Able < entry.Owed.Outstanding)
            .ToList();

        if (shortOf.Count == 0)
            return null;

        // "Left": people who already agreed for the policy hold the permission too, and no longer count.
        return string.Join(" ", shortOf.Select(entry => entry.Able == 0
            ? $"Nobody is left who can approve this for {entry.Owed.PolicyName}: it needs people in "
              + $"{entry.Owed.Scope.Groups()} holding {PermissionNames.AutomationWorkflowsApprove}, other than the person who "
              + "asked. It waits until somebody there is given that permission."
            : $"Only {entry.Able} more {(entry.Able == 1 ? "person" : "people")} in {entry.Owed.Scope.Groups()} holding "
              + $"{PermissionNames.AutomationWorkflowsApprove} can approve this for {entry.Owed.PolicyName}, and it needs "
              + $"{entry.Owed.Outstanding}."));
    }

    /// <summary>Whether <paramref name="policyId"/> asked here and still does.</summary>
    public bool StillAsks(Guid policyId) =>
        Requirements.Any(requirement => requirement.PolicyId == policyId) && !IsReleased(policyId);

    private bool IsReleased(Guid policyId) => Released?.Any(released => released.PolicyId == policyId) ?? false;

    internal PolicyApprovals Releasing(Guid policyId, string because)
    {
        var requirement = Requirements.Single(requirement => requirement.PolicyId == policyId);

        return this with { Released = [.. Released ?? [], new ReleasedPolicy(policyId, requirement.PolicyName, because)] };
    }

    internal PolicyApprovals With(Guid policyId, Guid userId, string? comment, DateTimeOffset at) =>
        this with
        {
            Approvals =
            [
                .. Approvals,
                new StepApproval(policyId, userId, at, string.IsNullOrWhiteSpace(comment) ? null : comment.Trim())
            ]
        };

    internal PolicyApprovals RejectedBy(Guid policyId, Guid userId, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A rejection must say why.");

        return this with { RejectedById = userId, RejectedBecause = reason.Trim(), RejectedFor = policyId };
    }

    public bool Equals(PolicyApprovals? other) =>
        other is not null && Requirements.SequenceEqual(other.Requirements) && Approvals.SequenceEqual(other.Approvals)
        && RejectedById == other.RejectedById && RejectedBecause == other.RejectedBecause && RejectedFor == other.RejectedFor
        && (Released ?? []).SequenceEqual(other.Released ?? []);

    public override int GetHashCode() => HashCode.Combine(Requirements.Count, Approvals.Count, RejectedById);
}
