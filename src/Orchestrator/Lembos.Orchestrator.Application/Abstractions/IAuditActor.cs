namespace Lembos.Orchestrator.Application.Abstractions;

/// <summary>
/// Says who the audit entries of a commit name. That is the principal that made the request (ADR003).
/// </summary>
/// <remarks>
/// It is the request's principal, not the aggregate's last modifier. Work at an instance carries whoever requested it
/// on every transition, so entries that named the modifier would name the requester for work that the Execution Agent
/// did. An entry answers who made this call. The actor is held for one commit, not injected into the context, because
/// the context is pooled and outlives the request.
/// </remarks>
public interface IAuditActor
{
    /// <summary>
    /// Until the returned handle is disposed, every entry the unit of work writes names <paramref name="principalId"/>.
    /// </summary>
    /// <param name="principalId">
    /// Null leaves the name to each aggregate's own audit fields, as for work done with no request, such as seeding.
    /// </param>
    /// <param name="actingAccountId">The service account that made the request for the principal; null when none did.</param>
    IDisposable ActingAs(Guid? principalId, Guid? actingAccountId);
}
