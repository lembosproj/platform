using System.Diagnostics;
using DispatchR.Abstractions.Send;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Application.Behaviors;

/// <summary>
/// One span per request, recording what was asked for, by whom, and how it ended.
/// </summary>
/// <remarks>
/// It is near the outside of the chain: only <see cref="DomainRejectionBehavior{TRequest,TResponse}"/> wraps it, and it
/// runs ahead of validation. A refused request is the outcome most worth recording, and nothing else records it. A
/// rejected command raises no domain event and never opens a unit of work. So without this, a
/// <c>ForbiddenException</c>, a validation failure or a policy denial leaves no trace anywhere. Queries are just as
/// invisible to the audit trail, because they have no domain events at all.
/// <para>
/// It is a span, not a log line, because the Orchestrator is not the only participant. A trace started here joins the
/// transport above it and the database and workflow calls below it, so one identifier follows a request across all of
/// them. Log lines would answer "did this happen", and nothing about where the time went or what it triggered.
/// </para>
/// <para>
/// This is a behavior, not transport middleware, because HTTP is not the only caller. Temporal activities and the
/// Platform Worker call the Application layer directly (ADR007), and those are exactly the paths whose failures are
/// hardest to see.
/// </para>
/// </remarks>
public sealed class TelemetryBehavior<TRequest, TResponse>(ICurrentPrincipal principal)
    : IPipelineBehavior<TRequest, ValueTask<TResponse>>
    where TRequest : class, IRequest<TRequest, ValueTask<TResponse>>
{
    /// <summary>
    /// Resolved once per closed generic, like the required permission. The main reason for the mediator is that
    /// dispatch does no reflection, and a lookup per request would lose that.
    /// </summary>
    private static readonly string RequestName = typeof(TRequest).Name;

    private static readonly string RequestType =
        typeof(ICommand).IsAssignableFrom(typeof(TRequest)) ? "command" : "query";

    public IRequestHandler<TRequest, ValueTask<TResponse>> NextPipeline { get; set; } = null!;

    public async ValueTask<TResponse> Handle(TRequest request, CancellationToken cancellationToken)
    {
        using var activity = OrchestratorTelemetry.Source.StartActivity($"{RequestType} {RequestName}", ActivityKind.Internal);

        // The request's *type* and the acting principal, never the request itself. Commands carry names and
        // email addresses, vault paths, and raw configuration values — serialising one into a span would
        // publish personal data and secrets to wherever traces are exported.
        activity?.SetTag("lembos.request", RequestName);
        activity?.SetTag("lembos.request.type", RequestType);
        activity?.SetTag("lembos.principal.id", principal.PrincipalId?.ToString() ?? "none");
        activity?.SetTag("lembos.principal.actor_id", principal.ActorId);

        try
        {
            var response = await NextPipeline.Handle(request, cancellationToken);
            activity?.SetTag("lembos.outcome", "succeeded");
            return response;
        }
        catch (Exception exception)
        {
            // The exception type is the outcome that matters — refused, invalid, not found, conflicted — and
            // it is safe to record. The message is not: domain and validation messages quote the values that
            // failed, which is the same payload this behavior deliberately does not capture.
            activity?.SetTag("lembos.outcome", Classify(exception));
            activity?.SetTag("lembos.error.type", exception.GetType().Name);
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
    }

    /// <summary>
    /// Groups a failure by what a reader would do about it. A refusal is a governance signal: repeated refusals are
    /// what probing looks like. A fault is an operational signal. Reporting them the same way would hide the refusals
    /// among the faults.
    /// </summary>
    private static string Classify(Exception exception) => exception switch
    {
        Exceptions.ForbiddenException => "refused",
        Exceptions.UnauthenticatedException => "unauthenticated",
        Exceptions.ValidationException => "invalid",
        Exceptions.NotFoundException => "not-found",
        Exceptions.StaleConcurrencyTokenException => "stale",
        Domain.Exceptions.OrchestratorDomainException => "rejected",
        OperationCanceledException => "cancelled",
        _ => "faulted"
    };
}
