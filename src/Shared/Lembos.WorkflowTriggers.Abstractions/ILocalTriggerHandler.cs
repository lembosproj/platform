namespace Lembos.WorkflowTriggers;

/// <summary>
/// Work a trigger owes that the service owning the table does itself, rather than starting a workflow for.
/// </summary>
/// <remarks>
/// <b>The same row, a different executor.</b> What the table guarantees does not depend on who does the work. The
/// row commits with the decision that owed it, one dispatcher at a time claims it, it is retried with backoff until
/// it succeeds, and it is ordered within its partition. Most of that work is done by someone else, such as a cloud
/// or another service, and belongs in a workflow. Some of it is this service deciding what comes next from data it
/// already holds. A workflow there would only be a round trip out to a worker and back through this service's API.
/// <para>
/// The handler is resolved for each dispatch, in a scope of its own. It commits through that scope's unit of
/// work. If it fails, the row is retried in the same way as a failed start.
/// </para>
/// </remarks>
public interface ILocalTriggerHandler
{
    /// <summary>The trigger's workflow type this handles in-process.</summary>
    string WorkflowType { get; }

    /// <param name="argument">The trigger's argument, rebuilt as the record it was written as.</param>
    Task HandleAsync(object argument, CancellationToken cancellationToken);
}
