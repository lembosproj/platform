using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Exceptions;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <param name="Type">An <c>EnvironmentType</c> value: <c>Shared</c> or <c>Dedicated</c>.</param>
/// <param name="Stage">
/// An <c>EnvironmentStage</c> value: <c>development</c>, <c>test</c>, <c>staging</c>, <c>production</c>.
/// It is not the same as Type. The stage says how far along the path to production the environment is. The type says
/// how it is shared.
/// </param>
/// <param name="OwnerId">
/// The platform Group accountable for this environment. Which workloads may reach it is a separate
/// question, answered by placement rules rather than by ownership.
/// </param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record CreateEnvironmentCommand(
    string Name,
    string Type,
    string Stage,
    Guid OwnerId,
    string? Description = null) : ICommand<CreateEnvironmentCommand>;

internal sealed class CreateEnvironmentCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CreateEnvironmentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CreateEnvironmentCommand request, CancellationToken cancellationToken)
    {
        var name = RequestMapping.ToQualifiedName(request.Name);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);

        if (await repository.GetByQualifiedNameAsync(name, cancellationToken) is not null)
            throw new OrchestratorDomainException($"An environment named '{name}' already exists.");

        var environment = new Environment(
            name,
            RequestMapping.ToEnum<EnvironmentType>(request.Type, "environment type"),
            EnvironmentHandlers.ToStage(request.Stage),
            request.OwnerId,
            request.Description,
            principal.PrincipalId);

        repository.Add(environment);
        return environment.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record RenameEnvironmentCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameEnvironmentCommand>, IExpectsConcurrencyToken;

internal sealed class RenameEnvironmentCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameEnvironmentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameEnvironmentCommand request, CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        var name = RequestMapping.ToQualifiedName(request.Name);

        if (name != environment.Name
            && await repository.GetByQualifiedNameAsync(name, cancellationToken) is not null)
        {
            throw new OrchestratorDomainException($"An environment named '{name}' already exists.");
        }

        environment.Rename(name, principal.PrincipalId);
        repository.Update(environment);
        return environment.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record UpdateEnvironmentDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateEnvironmentDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateEnvironmentDescriptionCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateEnvironmentDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        UpdateEnvironmentDescriptionCommand request,
        CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        environment.UpdateDescription(request.Description, principal.PrincipalId);

        repository.Update(environment);
        return environment.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record ChangeEnvironmentOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeEnvironmentOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeEnvironmentOwnerCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeEnvironmentOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangeEnvironmentOwnerCommand request,
        CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        await ownership.EnsureReachesAsync(request.OwnerId, environment.Name.ToString(), cancellationToken);

        environment.ChangeOwner(request.OwnerId, principal.PrincipalId);

        repository.Update(environment);
        return environment.Id;
    }
}

/// <summary>
/// Retires an environment: no new versions, no new realisations.
/// </summary>
/// <remarks>
/// It leaves running instances alone on purpose. Tearing them down as a side effect of an archive would be the most
/// destructive silent action in the model. Draining is done per slot, one at a time, with a plan that says what it
/// needs.
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsArchive)]
public sealed record ArchiveEnvironmentCommand(Guid Id, string Reason)
    : ICommand<ArchiveEnvironmentCommand>;

internal sealed class ArchiveEnvironmentCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ArchiveEnvironmentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ArchiveEnvironmentCommand request, CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        environment.Archive(request.Reason, principal.PrincipalId);

        repository.Update(environment);
        return environment.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsArchive)]
public sealed record RestoreEnvironmentCommand(Guid Id) : ICommand<RestoreEnvironmentCommand>;

internal sealed class RestoreEnvironmentCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RestoreEnvironmentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RestoreEnvironmentCommand request, CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        environment.Restore(principal.PrincipalId);

        repository.Update(environment);
        return environment.Id;
    }
}

/// <summary>
/// Stops every release from entering the environment until the freeze is lifted. It is for an incident or a change
/// window in production, while the stages below keep taking releases (ADR015). A freeze is not a cordon. A cordoned
/// slot takes no new placements but still takes rollouts. A frozen environment takes no release at all, updates
/// included.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record FreezeEnvironmentReleasesCommand(Guid Id, string Reason)
    : ICommand<FreezeEnvironmentReleasesCommand>;

internal sealed class FreezeEnvironmentReleasesCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<FreezeEnvironmentReleasesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(FreezeEnvironmentReleasesCommand request, CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        environment.FreezeReleases(request.Reason, principal.PrincipalId);

        repository.Update(environment);
        return environment.Id;
    }
}

/// <summary>Lets releases enter the environment again. Every release that waits on the freeze continues.</summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record UnfreezeEnvironmentReleasesCommand(Guid Id) : ICommand<UnfreezeEnvironmentReleasesCommand>;

internal sealed class UnfreezeEnvironmentReleasesCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UnfreezeEnvironmentReleasesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UnfreezeEnvironmentReleasesCommand request, CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        environment.UnfreezeReleases(principal.PrincipalId);

        repository.Update(environment);
        return environment.Id;
    }
}
