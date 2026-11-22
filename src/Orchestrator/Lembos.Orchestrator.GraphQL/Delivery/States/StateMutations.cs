using DispatchR;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.States;

/// <summary>
/// The state write fields. Terraform reads and writes the state itself over its <c>http</c> backend, never through
/// GraphQL.
/// </summary>
[MutationType]
public static partial class StateMutations
{
    /// <summary>Releases the lock on the state at an address, whatever holds it. Audited.</summary>
    [Operation<ForceUnlockStateCommand>]
    public static async Task<StateFileModel?> ForceUnlockStateAsync(
        ForceUnlockStateCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ForceUnlockStateCommand, Guid>(input, cancellationToken);
        return await mediator.SendAsync<GetStateFileQuery, StateFileModel?>(new GetStateFileQuery(input.Address), cancellationToken);
    }

    /// <summary>
    /// Gives an instance step group's tool access to the state the platform keeps for it. A mutation rather than a
    /// query, because it mints something usable with a lifetime.
    /// </summary>
    [Operation<IssueStateAccessCommand>]
    public static async Task<IssuedStateAccess> IssueStateAccessAsync(
        IssueStateAccessCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<IssueStateAccessCommand, IssuedStateAccess>(input, cancellationToken);
}
