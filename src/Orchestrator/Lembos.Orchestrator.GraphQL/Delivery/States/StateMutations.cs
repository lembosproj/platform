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
    public static Task<StateFilePayload> ForceUnlockStateAsync(
        ForceUnlockStateCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ForceUnlockStateCommand, Guid>(input, cancellationToken);
            return await mediator.SendAsync<GetStateFileQuery, StateFileModel?>(new GetStateFileQuery(input.Address), cancellationToken);
        }, StateFilePayload.Of, StateFilePayload.Refused);

    /// <summary>
    /// Gives an instance step group's tool access to the state the platform keeps for it. A mutation rather than a
    /// query, because it mints something usable with a lifetime.
    /// </summary>
    [Operation<IssueStateAccessCommand>]
    public static Task<IssuedStateAccessPayload> IssueStateAccessAsync(
        IssueStateAccessCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<IssueStateAccessCommand, IssuedStateAccess>(input, cancellationToken),
            IssuedStateAccessPayload.Of,
            IssuedStateAccessPayload.Refused);
}

public sealed record StateFilePayload(StateFileModel? StateFile, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static StateFilePayload Of(StateFileModel? stateFile) => new(stateFile, []);

    internal static StateFilePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

public sealed record IssuedStateAccessPayload(IssuedStateAccess? IssuedStateAccess, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static IssuedStateAccessPayload Of(IssuedStateAccess issuedStateAccess) => new(issuedStateAccess, []);

    internal static IssuedStateAccessPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
