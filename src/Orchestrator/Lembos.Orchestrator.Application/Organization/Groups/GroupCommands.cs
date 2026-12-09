using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Organization.Groups;

internal static class GroupHandlers
{
    internal const string EntityType = "Group";

    internal static async ValueTask<Group> LoadAsync(IGroupReader repository, Guid id, CancellationToken ct) =>
        await repository.GetAsync(id, ct) ?? throw new NotFoundException(EntityType, id);

    internal static async ValueTask EnsureNameIsFreeAsync(
        IGroupReader repository,
        string name,
        Guid? exceptId,
        CancellationToken ct)
    {
        var existing = await repository.GetByNameAsync(name, ct);
        if (existing is not null && existing.Id != exceptId)
            throw new OrchestratorDomainException($"A group named '{name}' already exists.");
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record CreateGroupCommand(
    string Name,
    string? Description = null,
    Guid? ParentGroupId = null,
    IReadOnlyList<string>? Tags = null,
    IReadOnlyList<EntityLinkDto>? Links = null) : ICommand<CreateGroupCommand>;

internal sealed class CreateGroupCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<CreateGroupCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateGroupCommand request, CancellationToken cancellationToken)
    {
        await GroupHandlers.EnsureNameIsFreeAsync(repository, request.Name, null, cancellationToken);

        if (request.ParentGroupId is { } parentId && await repository.GetAsync(parentId, cancellationToken) is null)
            throw new NotFoundException(GroupHandlers.EntityType, parentId);

        var group = new Group(
            request.Name,
            request.Description,
            request.ParentGroupId,
            request.Tags,
            RequestMapping.ToLinks(request.Links),
            principal.PrincipalId);

        repository.Add(group);
        return group.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record RenameGroupCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameGroupCommand>, IExpectsConcurrencyToken;

internal sealed class RenameGroupCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RenameGroupCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameGroupCommand request, CancellationToken cancellationToken)
    {
        var group = await GroupHandlers.LoadAsync(repository, request.Id, cancellationToken);
        await GroupHandlers.EnsureNameIsFreeAsync(repository, request.Name, group.Id, cancellationToken);

        group.UpdateName(request.Name, principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record UpdateGroupDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateGroupDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateGroupDescriptionCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<UpdateGroupDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UpdateGroupDescriptionCommand request, CancellationToken cancellationToken)
    {
        var group = await GroupHandlers.LoadAsync(repository, request.Id, cancellationToken);
        group.UpdateMetadata(request.Description, principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record SetGroupTagsCommand(Guid Id, IReadOnlyList<string> Tags)
    : ICommand<SetGroupTagsCommand>;

internal sealed class SetGroupTagsCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<SetGroupTagsCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetGroupTagsCommand request, CancellationToken cancellationToken)
    {
        var group = await GroupHandlers.LoadAsync(repository, request.Id, cancellationToken);
        group.ReplaceTags(request.Tags, principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsWrite)]
public sealed record SetGroupLinksCommand(Guid Id, IReadOnlyList<EntityLinkDto> Links)
    : ICommand<SetGroupLinksCommand>;

internal sealed class SetGroupLinksCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<SetGroupLinksCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetGroupLinksCommand request, CancellationToken cancellationToken)
    {
        var group = await GroupHandlers.LoadAsync(repository, request.Id, cancellationToken);
        group.ReplaceLinks(RequestMapping.ToLinks(request.Links), principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}

/// <summary>
/// Changes a group's parent. A group cannot move under itself or under one of its own subgroups, because a cycle in the
/// group tree would make working out ownership reach never end.
/// </summary>
/// <remarks>
/// A single Group cannot see the rest of the hierarchy, so the handler reads the ancestor chain of the new parent and
/// passes it in, and the aggregate checks itself against that chain.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationGroupsManage)]
public sealed record ChangeGroupParentCommand(Guid Id, Guid? ParentGroupId)
    : ICommand<ChangeGroupParentCommand>;

internal sealed class ChangeGroupParentCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ChangeGroupParentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ChangeGroupParentCommand request, CancellationToken cancellationToken)
    {
        var group = await GroupHandlers.LoadAsync(repository, request.Id, cancellationToken);

        IReadOnlyList<Guid> ancestorIds = [];
        if (request.ParentGroupId is { } parentId)
        {
            if (await repository.GetAsync(parentId, cancellationToken) is null)
                throw new NotFoundException(GroupHandlers.EntityType, parentId);

            // A cyclic group tree would make ownership reach fail to terminate, so the intended
            // parent's whole chain is resolved here and the aggregate checks itself against it.
            ancestorIds = await repository.GetAncestorIdsAsync(parentId, cancellationToken);
        }

        group.ChangeParent(request.ParentGroupId, ancestorIds, principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsManage)]
public sealed record AddGroupMemberCommand(Guid Id, Guid UserId)
    : ICommand<AddGroupMemberCommand>;

internal sealed class AddGroupMemberCommandHandler(
    IGroupRepository repository,
    IUserRepository users,
    ICurrentPrincipal principal) : IRequestHandler<AddGroupMemberCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(AddGroupMemberCommand request, CancellationToken cancellationToken)
    {
        var group = await repository.GetWithMembersAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(GroupHandlers.EntityType, request.Id);
        var user = await users.GetAsync(request.UserId, cancellationToken)
            ?? throw new NotFoundException("User", request.UserId);

        group.AddMember(user, principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsManage)]
public sealed record RemoveGroupMemberCommand(Guid Id, Guid UserId)
    : ICommand<RemoveGroupMemberCommand>;

internal sealed class RemoveGroupMemberCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RemoveGroupMemberCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveGroupMemberCommand request, CancellationToken cancellationToken)
    {
        var group = await repository.GetWithMembersAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(GroupHandlers.EntityType, request.Id);

        group.RemoveMember(request.UserId, principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsManage)]
public sealed record ArchiveGroupCommand(Guid Id) : ICommand<ArchiveGroupCommand>;

internal sealed class ArchiveGroupCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<ArchiveGroupCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveGroupCommand request, CancellationToken cancellationToken)
    {
        var group = await GroupHandlers.LoadAsync(repository, request.Id, cancellationToken);
        group.Archive(principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}

[RequiresPermission(PermissionNames.OrganizationGroupsManage)]
public sealed record RestoreGroupCommand(Guid Id) : ICommand<RestoreGroupCommand>;

internal sealed class RestoreGroupCommandHandler(
    IGroupRepository repository,
    ICurrentPrincipal principal) : IRequestHandler<RestoreGroupCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreGroupCommand request, CancellationToken cancellationToken)
    {
        var group = await GroupHandlers.LoadAsync(repository, request.Id, cancellationToken);
        group.Restore(principal.PrincipalId);
        repository.Update(group);
        return group.Id;
    }
}
