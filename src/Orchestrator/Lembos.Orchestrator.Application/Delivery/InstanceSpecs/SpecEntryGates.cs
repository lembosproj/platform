using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Governance;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>
/// What the entry gate of one environment asks now of a release of a spec's subject (ADR015). It holds the
/// promotion-time policies that apply there, a freeze, and a suspension of the subject's releases there. A gate with
/// none of these asks nothing.
/// </summary>
/// <param name="Frozen">
/// The freeze, in the words that a release waiting on it shows. Null when the environment is not frozen.
/// </param>
/// <param name="Suspended">
/// The suspension, in the words that a release waiting on it shows. Null when there is none.
/// </param>
public sealed record EntryGateDto(
    Guid EnvironmentId,
    string? Frozen,
    string? Suspended,
    IReadOnlyList<GatePolicyDto> Policies)
{
    /// <summary>
    /// Whether the gate asks a release anything: a policy applies there, the environment is frozen, or the subject's
    /// releases are suspended there.
    /// </summary>
    public bool AsksAnything => Frozen is not null || Suspended is not null || Policies.Count > 0;

    /// <summary>
    /// Whether every release stops there now, whatever it carries: the environment is frozen, the subject's releases
    /// are suspended there, or a policy refuses every release.
    /// </summary>
    public bool Holds => Frozen is not null || Suspended is not null || Policies.Any(policy => policy.Refuses);
}

/// <summary>One promotion-time policy that applies at an entry gate, and what it asks of a release there.</summary>
/// <param name="Refuses">Whether it refuses every release there now, whatever build it carries.</param>
/// <param name="Asks">
/// What it asks, one sentence for each ask, written for a person to read: who has to agree, and what it checks.
/// </param>
public sealed record GatePolicyDto(Guid PolicyId, string PolicyName, string VersionTag, bool Refuses, IReadOnlyList<string> Asks);

/// <summary>
/// What the entry gate of each environment asks of a release now. It covers every environment that a version of the
/// spec runs in, a draft included, so that each version's path can be drawn with its gates (ADR015). An environment
/// that only a withdrawn version names is left out, because no release walks it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Per environment, not per version.</b> What a gate asks depends only on the subject and the environment: the
/// facts its policy is judged by, the freeze and the suspension. So every version that runs there is asked the same.
/// </para>
/// <para>
/// <b>The gate's own evaluation</b> (<see cref="PromotionPolicyCheck"/>) runs with the facts that a release has
/// before it places anything. Only the build is missing, because a component's release brings it. A rule that reads
/// the build is shown as a check on each build. A build that fails the check is answered as the policy answers a
/// violation.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetInstanceSpecEntryGatesQuery(Guid Id) : IQuery<GetInstanceSpecEntryGatesQuery, IReadOnlyList<EntryGateDto>>;

internal sealed class GetInstanceSpecEntryGatesQueryHandler(
    IInstanceSpecReader specs,
    IEnvironmentReader environments,
    IComponentReader components,
    IResourceReader resources,
    IGroupReader groups,
    PromotionPolicyCheck promotionPolicy)
    : IRequestHandler<GetInstanceSpecEntryGatesQuery, ValueTask<IReadOnlyList<EntryGateDto>>>
{
    public async ValueTask<IReadOnlyList<EntryGateDto>> Handle(
        GetInstanceSpecEntryGatesQuery request,
        CancellationToken cancellationToken)
    {
        var spec = await specs.GetAsync(request.Id, cancellationToken)
                   ?? throw new NotFoundException(InstanceSpecHandlers.EntityType, request.Id);

        var environmentIds = spec.Versions
            .Where(version => version.Status != VersionStatus.Withdrawn)
            .SelectMany(version => version.Intent?.Entries ?? [])
            .Select(entry => entry.EnvironmentRef.Id)
            .Distinct()
            .ToList();

        if (environmentIds.Count == 0)
            return [];

        var owner = await OwnerNameAsync(spec, cancellationToken);
        var gates = new List<EntryGateDto>();

        foreach (var environmentId in environmentIds)
        {
            if (await environments.GetAsync(environmentId, cancellationToken) is not { } environment)
                continue;

            var asks = await promotionPolicy.AsksBeforeReleaseAsync(spec.SubjectRef, environment, cancellationToken);

            gates.Add(new EntryGateDto(
                environment.Id,
                environment.ReleasesFrozen ? ReleaseHoldCheck.Frozen(environment) : null,
                spec.SuspendsReleasesInto(environment.Id, environment.Stage) ? ReleaseHoldCheck.Suspended(spec, environment) : null,
                [.. asks.OrderBy(ask => ask.Decision.PolicyName, StringComparer.Ordinal).Select(ask => PolicyOf(ask, owner))]));
        }

        return gates;
    }

    /// <summary>
    /// The name of the group that owns the subject. The approvals are asked of its members, and it is the group that
    /// the gate's own approvals are counted from (ApproverCheck).
    /// </summary>
    private async ValueTask<string?> OwnerNameAsync(InstanceSpec spec, CancellationToken ct)
    {
        Guid? ownerId = spec.SubjectRef.Type switch
        {
            CatalogEntityTypes.Component => (await components.GetAsync(spec.SubjectRef.Id, ct))?.OwnerId,
            CatalogEntityTypes.Resource => (await resources.GetAsync(spec.SubjectRef.Id, ct))?.OwnerId,
            _ => null
        };

        return ownerId is { } id ? (await groups.GetAsync(id, ct))?.Name : null;
    }

    private static GatePolicyDto PolicyOf(PolicyAsks asks, string? owner)
    {
        var decision = asks.Decision;
        var lines = new List<string>();

        lines.AddRange(asks.Conditions.Select(condition => $"Only for a build where {condition}."));

        switch (decision.Outcome)
        {
            case PolicyDecisionOutcome.Denied:
                lines.Add($"Refuses every release here: {string.Join(" ", decision.Findings)}");
                break;
            case PolicyDecisionOutcome.Undecided:
                lines.Add($"Refuses every release here, as it cannot be decided: {string.Join(" ", decision.Findings)}");
                break;
            case PolicyDecisionOutcome.Warned:
                lines.AddRange(decision.Findings.Select(finding => $"Finds: {finding}"));
                break;
        }

        if (decision.Approval is { } approval)
            lines.Add($"Asks {Approvers(approval, owner)} to agree, other than the person who asks for the release.");

        lines.AddRange(asks.Checks.Select(check => $"Checks each build: {check}."));

        if (asks.Checks.Count > 0)
        {
            lines.Add(asks.IfCheckFails is { } needed
                ? $"A build that fails asks {Approvers(needed, owner)} to agree."
                : "A build that fails is refused.");
        }

        if (decision.ReleaseQueue is { } queue)
            lines.Add(QueueOf(queue));

        return new GatePolicyDto(decision.PolicyId, decision.PolicyName, decision.VersionTag, decision.Blocks, lines);
    }

    /// <summary>Who an approval is asked of: "1 person in Checkout Squad or a group above it".</summary>
    private static string Approvers(PolicyApprovalRequirement approval, string? owner)
    {
        var people = approval.Approvers == 1 ? "1 person" : $"{approval.Approvers} people";
        var from = owner is null
            ? approval.Scope.Groups()
            : approval.Scope == ApproverScope.OwningGroup ? owner : $"{owner} or a group above it";

        return $"{people} in {from}";
    }

    private static string QueueOf(ReleaseQueueDiscipline queue) => queue switch
    {
        ReleaseQueueDiscipline.InOrder => "Releases here go one at a time, oldest first.",
        ReleaseQueueDiscipline.Alongside => "Releases here do not queue: they deploy alongside one another.",
        _ => "Releases here go one at a time, and a newer one replaces any still waiting."
    };
}
