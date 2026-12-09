using System.Text.Json;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;

internal static class ExecutionTargetHandlers
{
    internal const string EntityType = "ExecutionTarget";

    internal static string Describe(ExecutionTarget target) => target.Name.ToString();

    /// <summary>
    /// The group that owns a target and every group above it. The target may name the credentials of these groups.
    /// </summary>
    /// <remarks>
    /// A credential's owner must be the target's owner or one of its ancestors. A credential is for its owner's
    /// subtree, as an installation's credential is for every team (ADR011, ADR018). This does not ask whether the
    /// caller reaches the credential: a team names the platform's AWS role without being able to change it.
    /// </remarks>
    internal static async ValueTask<IReadOnlyList<Guid>> OwnerChainAsync(
        IGroupReader groups,
        Guid targetOwnerId,
        CancellationToken ct) =>
        await groups.GetAncestorIdsAsync(targetOwnerId, ct);

    internal static async ValueTask<Credential> LoadCredentialAsync(
        ICredentialRepository credentials,
        Guid credentialId,
        CancellationToken ct) =>
        await credentials.GetAsync(credentialId, ct)
        ?? throw new NotFoundException(CredentialHandlers.EntityType, credentialId);

    /// <summary>
    /// What is built through a target: the instances built through it and not torn down, and the targets generated
    /// through it.
    /// </summary>
    internal static async ValueTask<TargetUse> UseOfAsync(
        IWorkloadInstanceReader workloads,
        IEnvironmentInstanceReader environments,
        IExecutionTargetReader targets,
        Guid targetId,
        CancellationToken ct)
    {
        var instances = (await workloads.GetStandingOnAsync(targetId, ct)).Count
                        + (await environments.GetStandingOnAsync(targetId, ct)).Count;
        var generated = await targets.GetGeneratedThroughAsync(targetId, ct);

        return new TargetUse(instances, [.. generated.Select(target => target.Name.ToString())]);
    }

    internal static ValueTask<ExecutionTarget> LoadAsync(
        IExecutionTargetReader repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct) =>
        OwnedEntities.LoadReachableAsync(
            repository.GetAsync, ownership, id, EntityType, Describe, ct);
}

/// <summary>
/// Connects a cloud account or a standalone cluster. It is an explicit action: no workflow ever registers a target.
/// </summary>
/// <param name="Connection">
/// Where it is, as the member named for its type. The set of types is closed. The type decides which credentials fit
/// and which blueprints can run here, so an operator is asked to assert neither.
/// </param>
/// <param name="Credential">
/// What it authenticates with: a credential that its owner's group or a group above it owns, or a new credential
/// registered with it.
/// </param>
/// <param name="Capabilities">
/// Qualitative claims this target advertises, such as <c>pci-dss</c> or <c>gpu</c>. Not <c>aws</c> or
/// <c>terraform</c>: whether a blueprint can run here comes from the type of <paramref name="Connection"/> and the
/// blueprint's tool, because a fact the platform can compute is one an operator can only get wrong.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsWrite)]
public sealed record RegisterExecutionTargetCommand(
    string Name,
    Guid OwnerId,
    ExecutionTargetConnectionInput Connection,
    TargetCredentialInput Credential,
    string? Description = null,
    IReadOnlyList<string>? Capabilities = null) : ICommand<RegisterExecutionTargetCommand>;

internal sealed class RegisterExecutionTargetCommandHandler(
    IExecutionTargetRepository repository,
    ICredentialRepository credentials,
    ICredentialProtector protector,
    IGroupReader groups,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RegisterExecutionTargetCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RegisterExecutionTargetCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var name = RequestMapping.ToQualifiedName(request.Name);
        var (connection, stateStore) = ExecutionTargetInputMapping.ToConnection(request.Connection);

        await ownership.EnsureReachesAsync(request.OwnerId, name.ToString(), cancellationToken);

        if (await repository.GetByNameAsync(name.ToString(), cancellationToken) is not null)
            throw new OrchestratorDomainException($"An execution target named '{name}' already exists.");

        var credential = ExecutionTargetInputMapping.One(request.Credential) switch
        {
            { Existing: { } id } => await ExecutionTargetHandlers.LoadCredentialAsync(credentials, id, cancellationToken),
            // Registered beside the target, so issued where the target is unless it says otherwise.
            { New: { } created } => await RegisterCredentialAsync(
                created, connection.CloudName, request.OwnerId, actorId, cancellationToken),
            _ => throw new InvalidOperationException("One member is set; it was counted.")
        };

        var target = ExecutionTarget.Register(
            name,
            connection,
            credential,
            await ExecutionTargetHandlers.OwnerChainAsync(groups, request.OwnerId, cancellationToken),
            request.OwnerId,
            request.Description,
            request.Capabilities,
            stateStore,
            actorId);

        repository.Add(target);
        return target.Id;
    }

    /// <remarks>
    /// The caller must hold the write permission for credentials here, because the command's own permission is the one
    /// for targets. One sheet writes two things, and neither permission implies the other.
    /// </remarks>
    private async ValueTask<Credential> RegisterCredentialAsync(
        NewCredentialInput input,
        string? cloud,
        Guid ownerId,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        if (!principal.HasPermission(Permission.InfrastructureCredentialsWrite))
        {
            throw new ForbiddenException(
                $"Registering a credential with the target needs {PermissionNames.InfrastructureCredentialsWrite}. "
                + "Name an existing one instead.");
        }

        var name = RequestMapping.ToQualifiedName(input.Name);

        if (await credentials.GetByNameAsync(name.ToString(), cancellationToken) is not null)
            throw new OrchestratorDomainException($"A credential named '{name}' already exists.");

        var (identity, secret, passphrase) = CredentialInputMapping.ToCredential(input.Credential, cloud);

        var credential = Credential.Register(
            name,
            identity,
            CredentialHandlers.Protect(protector, identity, secret, passphrase),
            ownerId,
            input.Description,
            actorId);

        credentials.Add(credential);
        return credential;
    }
}

/// <summary>Sets where a registered target now is, as a connection of the target's own type.</summary>
/// <param name="Connection">A member of the target's own type. A target keeps one type for its whole life.</param>
[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsWrite)]
public sealed record UpdateExecutionTargetConnectionCommand(Guid Id, ExecutionTargetConnectionInput Connection)
    : ICommand<UpdateExecutionTargetConnectionCommand>;

internal sealed class UpdateExecutionTargetConnectionCommandHandler(
    IExecutionTargetRepository repository,
    IWorkloadInstanceReader workloads,
    IEnvironmentInstanceReader environments,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<UpdateExecutionTargetConnectionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        UpdateExecutionTargetConnectionCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var target = await ExecutionTargetHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        // The type is the target's own, fixed for its life: the domain refuses a connection of another.
        var (connection, stateStore) = ExecutionTargetInputMapping.ToConnection(request.Connection);
        var use = await ExecutionTargetHandlers.UseOfAsync(workloads, environments, repository, target.Id, cancellationToken);
        target.UpdateConnection(connection, use, actorId);
        target.SetStateStore(stateStore, actorId);

        repository.Update(target);
        return target.Id;
    }
}

/// <summary>
/// Names another credential for the target to authenticate with. It is separate from the connection, so that changing
/// how the target authenticates cannot silently change which account is written to.
/// </summary>
/// <param name="CredentialId">
/// A credential of a type that the target's type takes, owned by the target's owner or an ancestor.
/// </param>
[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsWrite)]
public sealed record ChangeExecutionTargetCredentialCommand(Guid Id, Guid CredentialId)
    : ICommand<ChangeExecutionTargetCredentialCommand>;

internal sealed class ChangeExecutionTargetCredentialCommandHandler(
    IExecutionTargetRepository repository,
    ICredentialRepository credentials,
    IGroupReader groups,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<ChangeExecutionTargetCredentialCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangeExecutionTargetCredentialCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var target = await ExecutionTargetHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);
        var credential = await ExecutionTargetHandlers.LoadCredentialAsync(
            credentials, request.CredentialId, cancellationToken);

        target.ChangeCredential(
            credential, await ExecutionTargetHandlers.OwnerChainAsync(groups, target.OwnerId, cancellationToken), actorId);

        repository.Update(target);
        return target.Id;
    }
}

/// <summary>
/// Records what a connection check found.
/// </summary>
/// <remarks>
/// It records an observation, so it needs only the permission to record checks and is accepted in any target status.
/// It is separate from performing the check, because the check is I/O against another party's API, and the worker
/// performs it.
/// </remarks>
/// <param name="Step">The check step this answers. Null when other work found the result.</param>
[RequiresPermission(InternalPermissionNames.Checks.Record)]
public sealed record RecordExecutionTargetVerificationCommand(
    Guid Id,
    [property: AcceptedValues(typeof(VerificationStatus))] string Status,
    string? Message = null,
    WorkflowStepRef? Step = null) : ICommand<RecordExecutionTargetVerificationCommand>;

internal sealed class RecordExecutionTargetVerificationCommandHandler(
    IExecutionTargetRepository repository,
    IOwnershipGuard ownership,
    CheckStepResolver steps,
    ICurrentPrincipal principal,
    TimeProvider clock)
    : IRequestHandler<RecordExecutionTargetVerificationCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RecordExecutionTargetVerificationCommand request,
        CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        var check = await steps.OpenAsync(request.Step, target.ToRef(), cancellationToken);
        var status = RequestMapping.ToEnum<VerificationStatus>(request.Status, "verification status");

        target.RecordVerification(status, request.Message, clock.GetUtcNow(), check?.AskedUpTo, check?.Execution.Id);
        check?.Complete(new ProbeTargetReport(status, request.Message), principal.PrincipalId);

        repository.Update(target);
        return target.Id;
    }
}

/// <summary>
/// Asks for a target's connection to be checked again — after something outside the platform changed, such
/// as a role's trust policy, which nothing here would otherwise notice.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsWrite)]
public sealed record RequestExecutionTargetCheckCommand(Guid Id) : ICommand<RequestExecutionTargetCheckCommand>;

internal sealed class RequestExecutionTargetCheckCommandHandler(
    IExecutionTargetRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<RequestExecutionTargetCheckCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RequestExecutionTargetCheckCommand request,
        CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var target = await ExecutionTargetHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        target.RequestCheck(actorId);

        repository.Update(target);
        return target.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsWrite)]
public sealed record RenameExecutionTargetCommand(Guid Id, string Name, long? ExpectedConcurrencyToken = null)
    : ICommand<RenameExecutionTargetCommand>, IExpectsConcurrencyToken;

internal sealed class RenameExecutionTargetCommandHandler(
    IExecutionTargetRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameExecutionTargetCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RenameExecutionTargetCommand request, CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        var name = RequestMapping.ToQualifiedName(request.Name);

        var conflicting = await repository.GetByNameAsync(name.ToString(), cancellationToken);
        if (conflicting is not null && conflicting.Id != target.Id)
            throw new OrchestratorDomainException($"An execution target named '{name}' already exists.");

        target.Rename(name, principal.PrincipalId);
        repository.Update(target);
        return target.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsWrite)]
public sealed record UpdateExecutionTargetDescriptionCommand(Guid Id, string? Description, long? ExpectedConcurrencyToken = null)
    : ICommand<UpdateExecutionTargetDescriptionCommand>, IExpectsConcurrencyToken;

internal sealed class UpdateExecutionTargetDescriptionCommandHandler(
    IExecutionTargetRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UpdateExecutionTargetDescriptionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        UpdateExecutionTargetDescriptionCommand request,
        CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        target.UpdateDescription(request.Description, principal.PrincipalId);
        repository.Update(target);
        return target.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsWrite)]
public sealed record SetExecutionTargetCapabilitiesCommand(Guid Id, IReadOnlyList<string> Capabilities)
    : ICommand<SetExecutionTargetCapabilitiesCommand>;

internal sealed class SetExecutionTargetCapabilitiesCommandHandler(
    IExecutionTargetRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetExecutionTargetCapabilitiesCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        SetExecutionTargetCapabilitiesCommand request,
        CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        target.ReplaceCapabilities(request.Capabilities, principal.PrincipalId);
        repository.Update(target);
        return target.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsWrite)]
public sealed record ChangeExecutionTargetOwnerCommand(Guid Id, Guid OwnerId, long? ExpectedConcurrencyToken = null)
    : ICommand<ChangeExecutionTargetOwnerCommand>, IExpectsConcurrencyToken;

internal sealed class ChangeExecutionTargetOwnerCommandHandler(
    IExecutionTargetRepository repository,
    ICredentialRepository credentials,
    IGroupReader groups,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ChangeExecutionTargetOwnerCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        ChangeExecutionTargetOwnerCommand request,
        CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);
        await ownership.EnsureReachesAsync(request.OwnerId, target.Name.ToString(), cancellationToken);

        // Moved somewhere its credential is not for, it would be refused a session by the next step that reaches it
        // instead of here.
        if (target.Registered is { } registered)
        {
            var credential = await ExecutionTargetHandlers.LoadCredentialAsync(credentials, registered.CredentialId, cancellationToken);
            ExecutionTarget.EnsureMayName(
                credential, await ExecutionTargetHandlers.OwnerChainAsync(groups, request.OwnerId, cancellationToken));
        }

        target.ChangeOwner(request.OwnerId, principal.PrincipalId);
        repository.Update(target);
        return target.Id;
    }
}

/// <summary>
/// Stops new work from being routed here and lets work that is already placed finish. Draining is the step that makes
/// decommissioning safe: going straight to decommissioned would strand running work.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsArchive)]
public sealed record DrainExecutionTargetCommand(Guid Id, string? Reason = null)
    : ICommand<DrainExecutionTargetCommand>;

internal sealed class DrainExecutionTargetCommandHandler(
    IExecutionTargetRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DrainExecutionTargetCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DrainExecutionTargetCommand request, CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        target.SetDrainingStatus(request.Reason, principal.PrincipalId);
        repository.Update(target);
        return target.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsArchive)]
public sealed record ActivateExecutionTargetCommand(Guid Id)
    : ICommand<ActivateExecutionTargetCommand>;

internal sealed class ActivateExecutionTargetCommandHandler(
    IExecutionTargetRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ActivateExecutionTargetCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ActivateExecutionTargetCommand request, CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        target.SetActiveStatus(principal.PrincipalId);
        repository.Update(target);
        return target.Id;
    }
}

[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsArchive)]
public sealed record DecommissionExecutionTargetCommand(Guid Id)
    : ICommand<DecommissionExecutionTargetCommand>;

internal sealed class DecommissionExecutionTargetCommandHandler(
    IExecutionTargetRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DecommissionExecutionTargetCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        DecommissionExecutionTargetCommand request,
        CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        target.Decommission(principal.PrincipalId);
        repository.Update(target);
        return target.Id;
    }
}

/// <summary>
/// Turns a stored credential into short-lived material a step can authenticate with.
/// </summary>
/// <remarks>
/// <b>The only operation in the platform that returns a usable secret.</b> It is a command rather than a query, because
/// it is not a read. It mints something with a lifetime, and it writes an audit row every time.
/// <para>
/// It needs its own permission rather than <c>:read</c>. Reading a target and acting as it are different powers.
/// Everyone who administers the infrastructure needs the first. Only the execution agent needs the second.
/// </para>
/// <para>
/// <b>Only for the step that asked.</b> A session is for a workflow step. That step belongs to a running check of the
/// target (ADR018), or to a running instance step group whose first step chose the target (ADR011). The permission says
/// who may hold a session. This check says what the session is for, so an activity sent to the wrong place cannot open
/// a session on an account that was never chosen for it.
/// </para>
/// </remarks>
/// <param name="Step">The workflow step the session is for.</param>
[RequiresPermission(InternalPermissionNames.Execution.TargetSessions)]
public sealed record IssueExecutionTargetSessionCommand(
    Guid Id,
    WorkflowStepRef Step,
    int LifetimeMinutes = 60,
    string? Reason = null) : ICommand<IssueExecutionTargetSessionCommand, ExecutionTargetSession>;

internal sealed class IssueExecutionTargetSessionCommandHandler(
    IExecutionTargetRepository repository,
    ICredentialRepository credentials,
    IGroupReader groups,
    IExecutionTargetSessionBroker broker,
    IAuditLogRepository auditLog,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership,
    CheckStepResolver steps)
    : IRequestHandler<IssueExecutionTargetSessionCommand, ValueTask<ExecutionTargetSession>>
{
    public async ValueTask<ExecutionTargetSession> Handle(
        IssueExecutionTargetSessionCommand request,
        CancellationToken cancellationToken)
    {
        var target = await ExecutionTargetHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        // A decommissioned target's credential may still be valid, which is exactly why this is refused:
        // the surface is gone, and handing out keys to reach it invites work against something the
        // platform has already stopped tracking.
        if (target.Status == ExecutionTargetStatus.Decommissioned)
        {
            throw new OrchestratorDomainException(
                $"Execution target '{target.Name}' is decommissioned and issues no sessions.");
        }

        await steps.EnsureSessionAllowedAsync(request.Step, target.ToRef(), cancellationToken);

        var parent = target.Generated is { } generated ? await ParentOfAsync(target, generated, cancellationToken) : null;
        var named = parent ?? target;
        var registered = named.Registered
            ?? throw new OrchestratorDomainException($"'{named.Name}' names no credential to issue a session with.");
        var credential = await credentials.GetAsync(registered.CredentialId, cancellationToken)
            ?? throw new OrchestratorDomainException(
                $"'{named.Name}' names a credential that no longer exists. Name another one.");

        // Asked again at every issue, not only when the credential was named: either owner may have moved since, and
        // this is where the secret is read.
        ExecutionTarget.EnsureMayName(
            credential, await ExecutionTargetHandlers.OwnerChainAsync(groups, named.OwnerId, cancellationToken));

        var session = await broker.IssueAsync(
            target,
            parent,
            credential,
            TimeSpan.FromMinutes(Math.Clamp(request.LifetimeMinutes, 5, 12 * 60)),
            cancellationToken);

        // Written before the material is returned, and outside the caller's control: the row on the target answers
        // "who used this account, and when", and the one on the credential "where has this secret been used" — the
        // questions the whole credential design exists to keep answerable.
        var payload = JsonSerializer.Serialize(new
        {
            target = target.Name.ToString(),
            credential = credential.Name.ToString(),
            method = target.Method.ToString(),
            expiresAt = session.ExpiresAt,
            reason = request.Reason
        });

        auditLog.Add(new AuditLog(
            target.Id,
            InfrastructureEntityTypes.ExecutionTarget,
            "execution-target-session-issued",
            principal.PrincipalId,
            correlationId: null,
            payload: payload,
            description: EventWording.Because(
                $"Credential session issued with {credential.Name} by "
                + $"{EventWording.Term(target.Method.ToString())}, valid until "
                + EventWording.Moment(session.ExpiresAt),
                request.Reason),
            entityName: target.Name.ToString()));

        auditLog.Add(new AuditLog(
            credential.Id,
            InfrastructureEntityTypes.Credential,
            "credential-issued",
            principal.PrincipalId,
            correlationId: null,
            payload: payload,
            description: EventWording.Because(
                $"Issued for a session on {target.Name}, valid until {EventWording.Moment(session.ExpiresAt)}",
                request.Reason),
            entityName: credential.Name.ToString()));

        return session;
    }

    /// <summary>
    /// The registered target that <paramref name="target"/> is reached through, whose credential is exchanged.
    /// </summary>
    private async ValueTask<ExecutionTarget> ParentOfAsync(ExecutionTarget target, GeneratedOrigin generated, CancellationToken ct)
    {
        var parent = await repository.GetAsync(generated.Parent.Id, ct) is { Registered: not null } registered
            ? registered
            : throw new OrchestratorDomainException(
                $"'{target.Name}' is reached through a target that no longer exists.");

        return parent.Status == ExecutionTargetStatus.Decommissioned
            ? throw new OrchestratorDomainException(
                $"'{target.Name}' is reached through '{parent.Name}', which is decommissioned.")
            : parent;
    }
}
