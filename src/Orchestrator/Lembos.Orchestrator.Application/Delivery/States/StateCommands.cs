using System.Security.Cryptography;
using System.Text.Json;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Application.Delivery.States;

// ── Access ──

/// <summary>
/// Gives an instance step group's tool access to the state the platform stores for it: only that state, and only until
/// the access expires (ADR012).
/// </summary>
/// <remarks>
/// Issued per activity, as a session on a target is, so no access outlives the step it was issued for. A group that may
/// only plan is handed access that reads and locks and never writes.
/// </remarks>
/// <param name="Step">The instance step group's step the access is for.</param>
[RequiresPermission(InternalPermissionNames.Execution.State)]
public sealed record IssueStateAccessCommand(WorkflowStepRef Step, int LifetimeMinutes = 60)
    : ICommand<IssueStateAccessCommand, IssuedStateAccess>;

internal sealed class IssueStateAccessCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    IStateAccessTokenIssuer tokens) : IRequestHandler<IssueStateAccessCommand, ValueTask<IssuedStateAccess>>
{
    /// <summary>The user name on every request. The password says which group execution the request is for.</summary>
    internal const string Username = "lembos";

    public async ValueTask<IssuedStateAccess> Handle(IssueStateAccessCommand request, CancellationToken cancellationToken)
    {
        var context = await InstanceStepContext.LoadAsync(request.Step, executions, workflows, cancellationToken);
        var execution = context.Execution;

        if (execution.IsEnded)
            throw new OrchestratorDomainException($"Group '{execution.GroupKey}' has ended, so it can no longer use its state.");

        if (InstanceStepContext.ResolvedConfiguration(execution)?.ToolContext
            is not ModuleContext { State: PlatformState, StateAddress: var address })
        {
            throw new OrchestratorDomainException($"Group '{execution.GroupKey}' has no state stored by the platform.");
        }

        // A preview and a drift check read and lock the state, and never write it.
        var mayWrite = context.RequireGroup() is not (PreviewStepGroup or DriftCheckStepGroup);
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(request.LifetimeMinutes, 5, 12 * 60));
        var grant = new StateAccessGrant(execution.Id, address, mayWrite);

        return new IssuedStateAccess(address, Username, tokens.Issue(grant, expiresAt), expiresAt, grant.MayWrite);
    }
}

// ── What Terraform's backend asks ──

/// <summary>
/// The latest version of the state at an address, as Terraform's backend reads it. Null when none is kept.
/// </summary>
[RequiresPermission(InternalPermissionNames.Execution.State)]
public sealed record ReadStateQuery(string Address, string Token) : IQuery<ReadStateQuery, byte[]?>;

internal sealed class ReadStateQueryHandler(
    IStateFileReader files,
    StateAccessChecks accessChecks,
    IStateObjectStore objects) : IRequestHandler<ReadStateQuery, ValueTask<byte[]?>>
{
    public async ValueTask<byte[]?> Handle(ReadStateQuery request, CancellationToken cancellationToken)
    {
        await accessChecks.GrantedAsync(request.Token, request.Address, write: false, cancellationToken);

        if ((await files.GetByAddressAsync(request.Address, cancellationToken))?.Latest is not { } latest)
            return null;

        var content = await objects.GetAsync(latest.ObjectKey, cancellationToken)
            ?? throw new OrchestratorDomainException(
                $"Serial {latest.Serial} of the state at {request.Address} is recorded, and its bytes are gone from the store.");

        // What says the object read back is the one that was written, as a transcript's digest does.
        if (Digest(content) != latest.Digest)
        {
            throw new OrchestratorDomainException(
                $"Serial {latest.Serial} of the state at {request.Address} does not read back as it was written.");
        }

        return content;
    }

    internal static string Digest(byte[] content) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(content))}";
}

/// <summary>
/// The result of a lock request: the lock was taken, or other work holds it. It carries what the holding work sent when
/// it took the lock.
/// </summary>
public sealed record StateLockOutcome(bool Acquired, string HolderInfo);

/// <summary>Takes the lock on the state at an address for a group about to plan or apply it.</summary>
/// <param name="Info">Terraform's lock info as it sent it: its id, who, which operation, when.</param>
[RequiresPermission(InternalPermissionNames.Execution.State)]
public sealed record LockStateCommand(string Address, string Token, string Info)
    : ICommand<LockStateCommand, StateLockOutcome>;

internal sealed class LockStateCommandHandler(
    IStateFileRepository files,
    StateAccessChecks accessChecks) : IRequestHandler<LockStateCommand, ValueTask<StateLockOutcome>>
{
    public async ValueTask<StateLockOutcome> Handle(LockStateCommand request, CancellationToken cancellationToken)
    {
        var holder = await accessChecks.GrantedAsync(request.Token, request.Address, write: false, cancellationToken);
        var requested = new StateLock(StateRequestReader.LockId(request.Info), request.Info, holder, DateTimeOffset.UtcNow);

        var file = await files.GetByAddressAsync(request.Address, cancellationToken);

        if (file is null)
        {
            file = new StateFile(request.Address, null);
            files.Add(file);
        }
        else
        {
            files.Update(file);
        }

        var held = file.TryLock(requested);

        return new StateLockOutcome(held.Id == requested.Id && held.HolderId == holder, held.Info);
    }
}

/// <summary>Releases the lock a group took on the state at an address.</summary>
/// <param name="Info">Terraform's lock info, naming the lock it releases.</param>
[RequiresPermission(InternalPermissionNames.Execution.State)]
public sealed record UnlockStateCommand(string Address, string Token, string Info) : ICommand<UnlockStateCommand>;

internal sealed class UnlockStateCommandHandler(
    IStateFileRepository files,
    StateAccessChecks accessChecks) : IRequestHandler<UnlockStateCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UnlockStateCommand request, CancellationToken cancellationToken)
    {
        await accessChecks.GrantedAsync(request.Token, request.Address, write: false, cancellationToken);

        if (await files.GetByAddressAsync(request.Address, cancellationToken) is not { } file)
            return Guid.Empty;

        file.Unlock(StateRequestReader.LockId(request.Info));
        files.Update(file);

        return file.Id;
    }
}

/// <summary>Records a version of the state at an address, written by the group holding its lock.</summary>
/// <param name="LockId">The lock Terraform holds, which it names on every write.</param>
/// <param name="Content">The state as Terraform wrote it.</param>
[RequiresPermission(InternalPermissionNames.Execution.State)]
public sealed record WriteStateCommand(string Address, string Token, string? LockId, byte[] Content)
    : ICommand<WriteStateCommand>;

internal sealed class WriteStateCommandHandler(
    IStateFileRepository files,
    StateAccessChecks accessChecks,
    IStateObjectStore objects,
    ILogger<WriteStateCommandHandler> logger) : IRequestHandler<WriteStateCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(WriteStateCommand request, CancellationToken cancellationToken)
    {
        var holder = await accessChecks.GrantedAsync(request.Token, request.Address, write: true, cancellationToken);

        var file = await files.GetByAddressAsync(request.Address, cancellationToken)
            ?? throw new OrchestratorDomainException($"The state at {request.Address} is written under its lock, and none is held.");

        var (serial, lineage) = StateRequestReader.Identify(request.Content);
        var digest = ReadStateQueryHandler.Digest(request.Content);

        // The same version written again — a retried request — is already recorded and its object already kept.
        if (file.Latest is { } latest && latest.Serial == serial && latest.Digest == digest)
            return file.Id;

        // Kept before it is recorded: an object nothing names is only room, and a version naming no object is lost state.
        var objectKey = await objects.PutAsync(file.Id, request.Content, cancellationToken);

        var dropped = file.Write(
            new StateVersion(
                serial, lineage, request.Content.LongLength, digest, objectKey, holder, DateTimeOffset.UtcNow,
                StateRequestReader.CountResources(request.Content)),
            request.LockId);

        files.Update(file);

        foreach (var version in dropped)
        {
            try
            {
                await objects.DeleteAsync(version.ObjectKey, cancellationToken);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                // The version is no longer kept either way; its object is only taking room.
                logger.LogWarning(failure, "Could not remove serial {Serial} of the state at {Address}.", version.Serial, request.Address);
            }
        }

        return file.Id;
    }
}

// ── Somebody's act ──

/// <summary>
/// Releases the lock on the state at an address, whatever holds it. It is for work that ended without releasing its own
/// lock. Audited.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryStatesUnlock)]
public sealed record ForceUnlockStateCommand(string Address) : ICommand<ForceUnlockStateCommand>;

internal sealed class ForceUnlockStateCommandHandler(IStateFileRepository files, ICurrentPrincipal principal)
    : IRequestHandler<ForceUnlockStateCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ForceUnlockStateCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();
        var file = await files.GetByAddressAsync(request.Address, cancellationToken)
            ?? throw new NotFoundException("StateFile", request.Address);

        file.ForceUnlock(actorId);
        files.Update(file);

        return file.Id;
    }
}

/// <summary>Reads what Terraform's backend sends, for the parts that the platform keeps.</summary>
internal static class StateRequestReader
{

    /// <summary>The id in Terraform's lock info.</summary>
    internal static string LockId(string info)
    {
        try
        {
            using var document = JsonDocument.Parse(info);

            return document.RootElement.TryGetProperty("ID", out var id) && id.GetString() is { Length: > 0 } value
                ? value
                : throw new OrchestratorDomainException("Terraform's lock info names no ID.");
        }
        catch (JsonException)
        {
            throw new OrchestratorDomainException("Terraform's lock info is not JSON.");
        }
    }

    /// <summary>The serial and lineage a state says of itself.</summary>
    internal static (long Serial, string Lineage) Identify(byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;

            return root.TryGetProperty("serial", out var serial) && serial.TryGetInt64(out var number)
                   && root.TryGetProperty("lineage", out var lineage) && lineage.GetString() is { Length: > 0 } named
                ? (number, named)
                : throw new OrchestratorDomainException("A state names its serial and its lineage, and this names neither.");
        }
        catch (JsonException)
        {
            throw new OrchestratorDomainException("A state is Terraform's JSON, and this is not JSON.");
        }
    }

    /// <summary>
    /// How many resources a state records, without the data sources a module only reads. Null where it lists its
    /// resources in a way this does not know, so an unknown state is never taken for an empty one.
    /// </summary>
    internal static int? CountResources(byte[] content)
    {
        using var document = JsonDocument.Parse(content);

        if (!document.RootElement.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Array)
            return null;

        var count = 0;

        foreach (var resource in resources.EnumerateArray())
        {
            if (resource.ValueKind != JsonValueKind.Object || !resource.TryGetProperty("mode", out var mode))
                return null;

            if (mode.ValueEquals("data"))
                continue;

            if (!resource.TryGetProperty("instances", out var instances) || instances.ValueKind != JsonValueKind.Array)
                return null;

            count += instances.GetArrayLength();
        }

        return count;
    }
}
