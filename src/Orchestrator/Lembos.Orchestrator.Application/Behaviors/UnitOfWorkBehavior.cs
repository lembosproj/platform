using DispatchR.Abstractions.Send;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.Application.Common;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Application.Behaviors;

/// <summary>
/// Commits exactly one unit of work per command, after the handler returns.
/// </summary>
/// <remarks>
/// Handlers never call <c>SaveChangesAsync</c> themselves. One commit per command puts an aggregate's state change and
/// the audit entries derived from its domain events in the same transaction. A handler that saved halfway through could
/// leave a change recorded with no audit trail, or an audit trail for a change that was later rolled back.
/// <para>
/// Queries skip the commit entirely, instead of relying on there being nothing to flush, so a read path can never
/// write.
/// </para>
/// <para>
/// The commit's audit entries name the request's principal (<see cref="IAuditActor"/>). So a group's entries say that
/// the Execution Agent recorded its plan, not the person who asked for the workflow.
/// </para>
/// <para>
/// It is also where watching pages are told what changed. It happens here because this is the first moment the change
/// is real. A handler would announce before the transaction. An EF interceptor, the other obvious place, is not found
/// at all under this host's database registration, and then the announcement is missing without any error.
/// </para>
/// </remarks>
public sealed class UnitOfWorkBehavior<TRequest, TResponse>(
    IUnitOfWorkAccessor accessor,
    IAuditActor auditActor,
    ICurrentPrincipal principal,
    IEntityActivitySource activity,
    IEntityActivityChannel announcements,
    ILogger<UnitOfWorkBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, ValueTask<TResponse>>
    where TRequest : class, IRequest<TRequest, ValueTask<TResponse>>
{
    public IRequestHandler<TRequest, ValueTask<TResponse>> NextPipeline { get; set; } = null!;

    public async ValueTask<TResponse> Handle(TRequest request, CancellationToken cancellationToken)
    {
        var response = await NextPipeline.Handle(request, cancellationToken);

        if (request is ICommand)
        {
            using (auditActor.ActingAs(principal.PrincipalId, principal.ActorId))
                await accessor.UnitOfWork.SaveChangesAsync(cancellationToken);

            // After the commit, never before it. What a watching page does with this is re-read, and a
            // page told to re-read a change that has not landed sees the old state — which reads as a
            // workflow that moved and then moved back.
            foreach (var moved in activity.DrainActivity())
            {
                try
                {
                    logger.LogDebug(
                        "Announcing {EntityType} {EntityId} {Change} at concurrency token {ConcurrencyToken}.",
                        moved.Type, moved.Id, moved.Change, moved.ConcurrencyToken);
                    await announcements.PublishAsync(moved, cancellationToken);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    // A page that missed an update is one transition behind and catches up on the next.
                    // A command that failed because nobody could be told about it would be a build that
                    // stopped for the sake of a notification. Cancellation is not that: the commit is done,
                    // and the caller asked to stop, so it is told. Logged rather than silent, because a
                    // transport that drops every announcement looks exactly like one nobody is watching.
                    logger.LogDebug(
                        failure, "Could not announce {EntityType} {EntityId}.", moved.Type, moved.Id);
                }
            }

            // The same promise for a person's inbox, on their own topic and as the inbox type's activity: the bell
            // re-reads, and a bell that missed one catches up on the next.
            foreach (var recipient in activity.DrainInboxes())
            {
                try
                {
                    await announcements.PublishInboxAsync(recipient, cancellationToken);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    logger.LogDebug(failure, "Could not announce a change to {Recipient}'s inbox.", recipient);
                }
            }
        }

        return response;
    }
}
