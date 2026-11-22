namespace Lembos.Orchestrator.Application.Exceptions;

/// <summary>
/// A referenced aggregate does not exist. It is distinct from a domain exception. Nothing invalid was attempted: the
/// caller only named something that is not there. A transport layer maps it to 404, not 400.
/// </summary>
public sealed class NotFoundException(string entityType, object key)
    : Exception($"{entityType} '{key}' was not found.")
{
    public string EntityType { get; } = entityType;
    public object Key { get; } = key;
}

/// <summary>
/// The principal is authenticated but not allowed to do this. Raised by the permission layer (they
/// may not do this class of thing) or the ownership layer (they may not touch this entity).
/// </summary>
public sealed class ForbiddenException(string message) : Exception(message);

/// <summary>
/// No principal is attached to the request. Every command mutates audited state and records who did
/// it, so an unattributed command is rejected rather than written with a null actor.
/// </summary>
public sealed class UnauthenticatedException()
    : Exception("This operation requires an authenticated principal.");

/// <summary>Input failed validation before any aggregate was loaded.</summary>
public sealed class ValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("One or more validation errors occurred.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

/// <summary>
/// The caller edited the aggregate at a concurrency token that is no longer current. A transport maps it to the code a
/// lost concurrency race gets, because the answer is the same: re-read, then decide again.
/// </summary>
/// <remarks>
/// The message is written for the person who made the edit, and names neither token: what they need is to
/// see the newer state, not to compare two numbers.
/// </remarks>
public sealed class StaleConcurrencyTokenException(Guid id, long expected, long current)
    : Exception("Changed since you read it; re-read and try again.")
{
    public Guid Id { get; } = id;
    public long Expected { get; } = expected;
    public long Current { get; } = current;
}

/// <summary>
/// The domain refused what was asked, because doing it would break one of its rules. A transport maps it to a
/// conflict: the request was understood, but it is not allowed in the current state.
/// </summary>
/// <remarks>
/// The Application's own name for a domain rejection, so a caller of this layer handles one exception family
/// and never needs the domain to do it. The domain's exception is kept as the inner exception.
/// </remarks>
public sealed class RuleViolationException(string message, Exception inner) : Exception(message, inner);
