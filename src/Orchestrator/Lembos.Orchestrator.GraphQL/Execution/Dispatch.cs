using DispatchR;
using DispatchR.Abstractions.Send;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>The one way a root field reaches the Application layer, so ADR008's pipeline runs for each one.</summary>
/// <remarks>
/// Hot Chocolate opens a new service scope per async resolver. So each root field gets its own
/// <c>OrchestratorDbContext</c> and unit of work, and each mutation in a multi-mutation operation commits on its own.
/// </remarks>
internal static class Dispatch
{
    internal static async Task<TResponse> SendAsync<TRequest, TResponse>(
        this IMediator mediator,
        TRequest request,
        CancellationToken ct)
        where TRequest : class, IRequest<TRequest, ValueTask<TResponse>> =>
        await mediator.Send(request, ct);
}
