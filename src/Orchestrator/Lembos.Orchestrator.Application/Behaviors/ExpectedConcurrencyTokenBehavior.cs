using DispatchR.Abstractions.Send;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Behaviors;

/// <summary>
/// Refuses an edit made against a concurrency token of its aggregate that is no longer current, when the caller
/// says which one it read (see ADR008).
/// </summary>
/// <remarks>
/// <para>
/// It is innermost, inside the unit of work, so the check below runs before the commit and not after it. Whatever
/// loads the aggregate makes the comparison itself (see <see cref="IExpectedConcurrencyToken"/>). That is why this
/// behavior holds the expectation and does not read a token of its own.
/// </para>
/// <para>
/// A handler that never loaded the aggregate compared nothing. Its command would overwrite whatever is there, while it
/// reports that the token was checked. So this is refused as a fault, not let through. It is a command marked
/// <see cref="IExpectsConcurrencyToken"/> whose handler does not load what the marker names.
/// </para>
/// </remarks>
public sealed class ExpectedConcurrencyTokenBehavior<TRequest, TResponse>(IExpectedConcurrencyToken expected)
    : IPipelineBehavior<TRequest, ValueTask<TResponse>>
    where TRequest : class, IRequest<TRequest, ValueTask<TResponse>>
{
    public IRequestHandler<TRequest, ValueTask<TResponse>> NextPipeline { get; set; } = null!;

    public async ValueTask<TResponse> Handle(TRequest request, CancellationToken cancellationToken)
    {
        if (request is not IExpectsConcurrencyToken { ExpectedConcurrencyToken: { } concurrencyToken } edit)
            return await NextPipeline.Handle(request, cancellationToken);

        using var holding = expected.Expect(edit.Id, concurrencyToken);

        var response = await NextPipeline.Handle(request, cancellationToken);

        if (!expected.Compared)
        {
            throw new InvalidOperationException(
                $"{typeof(TRequest).Name} expects a concurrency token of {edit.Id}, and its handler never loaded it.");
        }

        return response;
    }
}
