using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Delivery.States;

/// <summary>
/// What a state access token says: who holds it, for which address, and whether it may write.
/// </summary>
/// <param name="HolderId">The instance step group's execution the access was given to.</param>
public sealed record StateAccessGrant(Guid HolderId, string Address, bool MayWrite);

/// <summary>
/// The access that a group's tool is given to the state the platform keeps for it, in the form Terraform's <c>http</c>
/// backend takes: a username and password on every request to the address.
/// </summary>
/// <param name="Address">The instance's state address, which the endpoint is reached at.</param>
/// <param name="Password">
/// A usable secret, bound to the group execution and the address, and valid until it expires.
/// </param>
/// <param name="MayWrite">False for work that may only plan, whose tool reads and locks but never writes.</param>
public sealed record IssuedStateAccess(string Address, string Username, string Password, DateTimeOffset ExpiresAt, bool MayWrite);

/// <summary>Mints and reads the tokens a group's tool presents for its state.</summary>
/// <remarks>
/// The token carries all of the authority. Terraform's backend sends a username and password and nothing else. So the
/// token says which group execution it is for, which address, and whether it may write, and it is refused once it
/// expires.
/// </remarks>
public interface IStateAccessTokenIssuer
{
    string Issue(StateAccessGrant grant, DateTimeOffset expiresAt);

    /// <returns>Null for a token this platform did not issue, or one that expired.</returns>
    StateAccessGrant? Read(string token);
}

/// <summary>Stores the bytes of each version of kept state, encrypted, beside step transcripts (ADR013).</summary>
public interface IStateObjectStore
{
    /// <returns>The key the bytes are kept under, which <see cref="GetAsync"/> reads back.</returns>
    Task<string> PutAsync(Guid stateFileId, byte[] content, CancellationToken ct = default);

    /// <returns>Null where the object is gone.</returns>
    Task<byte[]?> GetAsync(string objectKey, CancellationToken ct = default);

    Task DeleteAsync(string objectKey, CancellationToken ct = default);
}

/// <summary>
/// A request for kept state that its token does not allow. The token was not issued here, or it is not for this
/// request.
/// </summary>
/// <remarks>
/// It belongs to the Application layer and is not a domain rejection, because the request asked nothing that the
/// aggregate decides. A transport uses it to tell "sign in" apart from "not this", in the same way it tells a forbidden
/// request apart from a refused one.
/// </remarks>
/// <param name="unrecognised">
/// True when this platform did not issue the token or it has expired. False when the token is not for this request.
/// </param>
public sealed class StateAccessRefusedException(string message, bool unrecognised) : Exception(message)
{
    public bool Unrecognised { get; } = unrecognised;
}

/// <summary>
/// Checks a state access token. It must be for this address, it must allow writing when the request writes, and its
/// holder must still be working at that address: a running instance step group whose first step chose that state.
/// </summary>
internal sealed class StateAccessChecks(
    IStateAccessTokenIssuer tokens,
    IGroupExecutionReader executions,
    IWorkflowReader workflows)
{
    /// <returns>The holder's id. A lock and a state version record it.</returns>
    public async ValueTask<Guid> GrantedAsync(string token, string address, bool write, CancellationToken ct)
    {
        var grant = tokens.Read(token)
            ?? throw new StateAccessRefusedException("This state access was not issued by the platform, or has expired.", unrecognised: true);

        if (!string.Equals(grant.Address, address, StringComparison.Ordinal))
            throw new StateAccessRefusedException($"This access was issued for the state at {grant.Address}, not {address}.", false);

        if (write && !grant.MayWrite)
            throw new StateAccessRefusedException($"{grant.HolderId} may only plan, so it can read its state but never write it.", false);

        var execution = await executions.GetAsync(grant.HolderId, ct)
            ?? throw new StateAccessRefusedException($"{grant.HolderId} is no longer a group execution.", false);

        if (execution.IsEnded
            || (await workflows.GetAsync(execution.WorkflowId, ct))?.FindAttempt(execution.Attempt) is not { IsRunning: true })
        {
            throw new StateAccessRefusedException(
                $"Group '{execution.GroupKey}' of workflow {execution.WorkflowId} has ended, so it can no longer use its state.", false);
        }

        if (InstanceStepContext.ResolvedConfiguration(execution)?.ToolContext is not ModuleContext { State: PlatformState, StateAddress: var resolved }
            || resolved != address)
        {
            throw new StateAccessRefusedException(
                $"Group '{execution.GroupKey}' of workflow {execution.WorkflowId} has no state stored by the platform at {address}.", false);
        }

        return execution.Id;
    }
}
