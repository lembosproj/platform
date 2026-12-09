using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.PlacementRules;

internal static class PlacementRuleHandlers
{
    internal const string EntityType = "PlacementRule";

    internal static async ValueTask<PlacementRule> LoadAsync(
        IPlacementRuleReader repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct)
    {
        var rule = await repository.GetAsync(id, ct) ?? throw new NotFoundException(EntityType, id);
        await ownership.EnsureReachesAsync(rule.OwnerId, rule.Name.ToString(), ct);
        return rule;
    }

    internal static WorkloadSelector ToWorkloadSelector(WorkloadSelectorDto? selector)
    {
        if (selector is null)
            return WorkloadSelector.Any;

        // A subject names both halves of an EntityRef or neither. Assembling one from a type with no
        // id — or an id with no type — would produce a pointer that looks structured and points
        // nowhere.
        var subjectRef = (selector.SubjectType, selector.SubjectId) switch
        {
            ({ } type, { } id) => EntityRef.To(type, id),
            (null, null) => null,
            _ => throw new OrchestratorDomainException(
                "A workload selector's subject needs both its type and its id.")
        };

        return new WorkloadSelector(
            selector.BusinessDomainId is { } domainId
                ? EntityRef.To(CatalogEntityTypes.BusinessDomain, domainId)
                : null,
            selector.SoftwareSystemId is { } systemId
                ? EntityRef.To(CatalogEntityTypes.SoftwareSystem, systemId)
                : null,
            subjectRef,
            selector.OwnerGroupId is { } groupId ? EntityRef.To(OrganizationEntityTypes.Group, groupId) : null,
            string.IsNullOrWhiteSpace(selector.BlueprintType)
                ? null
                : RequestMapping.ToEnum<BlueprintType>(selector.BlueprintType, "blueprint type"));
    }

    internal static EnvironmentSelector ToEnvironmentSelector(EnvironmentSelectorDto? selector)
    {
        if (selector is null)
            return EnvironmentSelector.Any;

        return new EnvironmentSelector(
            selector.EnvironmentId is { } environmentId
                ? EntityRef.To(DeliveryEntityTypes.Environment, environmentId)
                : null,
            string.IsNullOrWhiteSpace(selector.EnvironmentType)
                ? null
                : RequestMapping.ToEnum<EnvironmentType>(selector.EnvironmentType, "environment type"),
            EnvironmentHandlers.ToStageOrNull(selector.Stage));
    }

    /// <summary>A rule's slot restriction, as the caller sent it. Null or an empty list restricts nothing.</summary>
    internal static IReadOnlyList<SlotReference> ToSlotReferences(IReadOnlyList<SlotReferenceDto>? slots) =>
        [.. (slots ?? []).Select(slot => SlotReference.In(slot.EnvironmentId, slot.SlotName))];
}

/// <param name="Mode">
/// <c>Allow</c> or <c>Deny</c>. A deny wins only by being more specific, never because it is a deny. If a broad deny
/// always beat a narrow allow, nobody could write the narrow rule.
/// </param>
/// <param name="AllowedSlots">
/// The concrete slots that an admitted workload may occupy. Usually this is omitted or empty, and then it restricts
/// nothing, because the workload's own spec version declares which slots it wants. A <c>Deny</c> rule refuses any
/// list, because nothing that it turns away has slots to restrict.
/// </param>
/// <param name="Priority">
/// Tie-break between rules of equal specificity. Higher wins. Specificity is compared first, so this
/// cannot make a broad rule outrank a narrow one.
/// </param>
[RequiresPermission(PermissionNames.DeliveryPlacementRulesWrite)]
public sealed record CreatePlacementRuleCommand(
    string Name,
    Guid OwnerId,
    [property: AcceptedValues(typeof(PlacementMode))] string Mode,
    WorkloadSelectorDto? WorkloadSelector = null,
    EnvironmentSelectorDto? EnvironmentSelector = null,
    IReadOnlyList<SlotReferenceDto>? AllowedSlots = null,
    int Priority = 0,
    string? Description = null) : ICommand<CreatePlacementRuleCommand>;

internal sealed class CreatePlacementRuleCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreatePlacementRuleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreatePlacementRuleCommand request, CancellationToken cancellationToken)
    {
        var name = RequestMapping.ToQualifiedName(request.Name);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);

        if (await repository.GetByQualifiedNameAsync(name, cancellationToken) is not null)
            throw new OrchestratorDomainException($"A placement rule named '{name}' already exists.");

        var rule = new PlacementRule(
            name,
            request.OwnerId,
            PlacementRuleHandlers.ToWorkloadSelector(request.WorkloadSelector),
            PlacementRuleHandlers.ToEnvironmentSelector(request.EnvironmentSelector),
            RequestMapping.ToEnum<PlacementMode>(request.Mode, "placement mode"),
            PlacementRuleHandlers.ToSlotReferences(request.AllowedSlots),
            request.Priority,
            request.Description,
            principal.PrincipalId);

        repository.Add(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesWrite)]
public sealed record UpdatePlacementRuleWorkloadSelectorCommand(
    Guid Id,
    WorkloadSelectorDto? WorkloadSelector) : ICommand<UpdatePlacementRuleWorkloadSelectorCommand>;

internal sealed class UpdatePlacementRuleWorkloadSelectorCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<UpdatePlacementRuleWorkloadSelectorCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        UpdatePlacementRuleWorkloadSelectorCommand request,
        CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.UpdateWorkloadSelector(
            PlacementRuleHandlers.ToWorkloadSelector(request.WorkloadSelector), principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesWrite)]
public sealed record UpdatePlacementRuleEnvironmentSelectorCommand(
    Guid Id,
    EnvironmentSelectorDto? EnvironmentSelector) : ICommand<UpdatePlacementRuleEnvironmentSelectorCommand>;

internal sealed class UpdatePlacementRuleEnvironmentSelectorCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<UpdatePlacementRuleEnvironmentSelectorCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        UpdatePlacementRuleEnvironmentSelectorCommand request,
        CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.UpdateEnvironmentSelector(
            PlacementRuleHandlers.ToEnvironmentSelector(request.EnvironmentSelector), principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesWrite)]
public sealed record UpdatePlacementRuleAllowedSlotsCommand(
    Guid Id,
    IReadOnlyList<SlotReferenceDto> AllowedSlots) : ICommand<UpdatePlacementRuleAllowedSlotsCommand>;

internal sealed class UpdatePlacementRuleAllowedSlotsCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdatePlacementRuleAllowedSlotsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        UpdatePlacementRuleAllowedSlotsCommand request,
        CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        // Empty lifts the restriction, which is a decision a platform team makes as deliberately as
        // setting one.
        rule.UpdateAllowedSlots(
            PlacementRuleHandlers.ToSlotReferences(request.AllowedSlots),
            principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesWrite)]
public sealed record ChangePlacementRuleModeCommand(Guid Id, [property: AcceptedValues(typeof(PlacementMode))] string Mode)
    : ICommand<ChangePlacementRuleModeCommand>;

internal sealed class ChangePlacementRuleModeCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangePlacementRuleModeCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangePlacementRuleModeCommand request,
        CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.ChangeMode(
            RequestMapping.ToEnum<PlacementMode>(request.Mode, "placement mode"), principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesWrite)]
public sealed record ChangePlacementRulePriorityCommand(Guid Id, int Priority)
    : ICommand<ChangePlacementRulePriorityCommand>;

internal sealed class ChangePlacementRulePriorityCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangePlacementRulePriorityCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangePlacementRulePriorityCommand request,
        CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.ChangePriority(request.Priority, principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesWrite)]
public sealed record RenamePlacementRuleCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenamePlacementRuleCommand>, IExpectsConcurrencyToken;

internal sealed class RenamePlacementRuleCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenamePlacementRuleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenamePlacementRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        if (name != rule.Name
            && await repository.GetByQualifiedNameAsync(name, cancellationToken) is not null)
        {
            throw new OrchestratorDomainException($"A placement rule named '{name}' already exists.");
        }

        rule.Rename(name, principal.PrincipalId);
        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesWrite)]
public sealed record UpdatePlacementRuleDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdatePlacementRuleDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdatePlacementRuleDescriptionCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdatePlacementRuleDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        UpdatePlacementRuleDescriptionCommand request,
        CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.UpdateDescription(request.Description, principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesArchive)]
public sealed record SuspendPlacementRuleCommand(Guid Id, string Reason)
    : ICommand<SuspendPlacementRuleCommand>;

internal sealed class SuspendPlacementRuleCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SuspendPlacementRuleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SuspendPlacementRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.Suspend(request.Reason, principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesArchive)]
public sealed record ResumePlacementRuleCommand(Guid Id) : ICommand<ResumePlacementRuleCommand>;

internal sealed class ResumePlacementRuleCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ResumePlacementRuleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ResumePlacementRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.Resume(principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesArchive)]
public sealed record ArchivePlacementRuleCommand(Guid Id, string Reason)
    : ICommand<ArchivePlacementRuleCommand>;

internal sealed class ArchivePlacementRuleCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchivePlacementRuleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchivePlacementRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.Archive(request.Reason, principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryPlacementRulesArchive)]
public sealed record RestorePlacementRuleCommand(Guid Id) : ICommand<RestorePlacementRuleCommand>;

internal sealed class RestorePlacementRuleCommandHandler(
    IPlacementRuleRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestorePlacementRuleCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestorePlacementRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await PlacementRuleHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        rule.Restore(principal.PrincipalId);

        repository.Update(rule);
        return rule.Id;
    }
}
