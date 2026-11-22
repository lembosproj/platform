using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Where people stand toward the group that owns a piece of work, and whether the approvals a step asks for can be
/// given by anybody but the person who asked for it (ADR006).
/// </summary>
/// <remarks>
/// The people counted are those an approval's notification is sent to: the active members of the group that owns the
/// work and of each group above it. Each person is counted at the nearest of these groups. Where too few of them may
/// give what is asked, the step says so as it starts to wait, rather than reading as waiting for people who do not
/// exist.
/// </remarks>
public sealed class ApproverCheck(
    INotificationAudienceResolver audience,
    IComponentReader components,
    IResourceReader resources,
    IEnvironmentInstanceReader instances)
{
    /// <summary>
    /// Why <paramref name="requirements"/> cannot all be met by people other than <paramref name="requestedById"/> near
    /// the work that <paramref name="group"/> does. Null where they can, or where the work has no owner to look from.
    /// </summary>
    public async Task<string?> ShortfallAsync(
        Workflow workflow,
        StepGroup group,
        IReadOnlyList<ApprovalRequirement> requirements,
        Guid? requestedById,
        CancellationToken ct)
    {
        if (requirements.Count == 0 || await OwnerOfAsync(workflow, group, ct) is not { } ownerId)
            return null;

        var approvers = (await NearAsync(ownerId, ct))
            .Where(near => near.Person.Permissions.Contains(PermissionNames.AutomationWorkflowsApprove, StringComparer.Ordinal))
            .Select(near => (near.Person.UserId, near.Standing));

        return new PolicyApprovals(requirements, []).ShortfallAmong(approvers, requestedById);
    }

    /// <summary>
    /// Where <paramref name="userId"/> stands toward the group that owns the work that <paramref name="group"/> does.
    /// </summary>
    public async Task<OwnerStanding> StandingOfAsync(Workflow workflow, StepGroup group, Guid userId, CancellationToken ct) =>
        await OwnerOfAsync(workflow, group, ct) is { } ownerId
            ? (await NearAsync(ownerId, ct)).FirstOrDefault(near => near.Person.UserId == userId).Standing
            : OwnerStanding.Outside;

    /// <summary>
    /// The active members of the group <paramref name="ownerId"/> and of each group above it, each with where they
    /// stand: in the owning group, or in a group above it.
    /// </summary>
    public async Task<IReadOnlyList<(Addressee Person, OwnerStanding Standing)>> NearAsync(Guid ownerId, CancellationToken ct) =>
    [
        .. (await audience.GetMembersUpwardAsync(ownerId, ct)).SelectMany((level, depth) => level.Select(person =>
            (person, depth == 0 ? OwnerStanding.OwningGroup : OwnerStanding.GroupAbove)))
    ];

    /// <summary>
    /// The group that owns the work a step group does: its component's or resource's, or its environment level's.
    /// </summary>
    public async Task<Guid?> OwnerOfAsync(Workflow workflow, StepGroup group, CancellationToken ct) => group switch
    {
        InstanceStepGroup { Level: InstanceType.Foundation or InstanceType.Slot } level =>
            (await instances.GetLevelAsync(level.RequireInstance().Id, ct))?.OwnerId,
        InstanceStepGroup or DestinationStepGroup when workflow.Subject.Type == CatalogEntityTypes.Component =>
            (await components.GetAsync(workflow.Subject.Id, ct))?.OwnerId,
        InstanceStepGroup or DestinationStepGroup when workflow.Subject.Type == CatalogEntityTypes.Resource =>
            (await resources.GetAsync(workflow.Subject.Id, ct))?.OwnerId,
        _ => null
    };
}
