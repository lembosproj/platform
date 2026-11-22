using DispatchR.Abstractions.Send;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Behaviors;

/// <summary>
/// Turns a domain rejection into the Application's own <see cref="RuleViolationException"/> on the way out.
/// </summary>
/// <remarks>
/// <para>
/// It is outermost, so everything inside it, telemetry included, still sees the domain's exception as thrown. And the
/// translation covers the whole pipeline, including the unit of work's commit.
/// </para>
/// <para>
/// This gives the layer a boundary. A caller of the Application layer, mainly the schema, maps the Application's
/// exceptions and never has to name a domain type to do it.
/// </para>
/// </remarks>
public sealed class DomainRejectionBehavior<TRequest, TResponse>
    : IPipelineBehavior<TRequest, ValueTask<TResponse>>
    where TRequest : class, IRequest<TRequest, ValueTask<TResponse>>
{
    public IRequestHandler<TRequest, ValueTask<TResponse>> NextPipeline { get; set; } = null!;

    public async ValueTask<TResponse> Handle(TRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await NextPipeline.Handle(request, cancellationToken);
        }
        catch (OrchestratorDomainException rejection)
        {
            throw new RuleViolationException(rejection.Message, rejection);
        }
    }
}
