using Lembos.Orchestrator.Application.Exceptions;

namespace Lembos.Orchestrator.GraphQL.Execution;

// ── What every mutation answers ──
//
// A mutation returns a payload: what it changed, or the refusals a caller acts on (see ADR009). A refusal about the
// request itself (not signed in, not allowed, rate limited, unexpected) stays a GraphQL error, as it is for a query.

/// <summary>A mutation's answer: what it returns, or why it was refused.</summary>
[InterfaceType("Payload")]
public interface IPayload
{
    IReadOnlyList<IMutationError> Errors { get; }
}

/// <summary>
/// The answer of a mutation only the platform's own machines may send: what it returns, or why it was refused.
/// </summary>
/// <remarks>
/// Its own interface, not <see cref="IPayload"/>: the public schema keeps every type that implements an interface it
/// reaches, so a payload of an internal mutation that implemented <c>Payload</c> would bring its access and session
/// types into the public contract (see ADR009). Pinned by <c>SchemaSurfaceTests</c>.
/// </remarks>
[InterfaceType("InternalPayload")]
public interface IInternalPayload
{
    IReadOnlyList<IMutationError> Errors { get; }
}

/// <summary>A refusal a caller acts on, returned in a mutation's payload.</summary>
[InterfaceType("Error")]
public interface ICallerError
{
    string Message { get; }
}

/// <summary>Every refusal a mutation's payload can hold.</summary>
/// <remarks>
/// A typed error for one rule joins this union later. GraphQL counts a new member as a change that does not break a
/// caller who reads <c>... on Error { message }</c>.
/// </remarks>
[UnionType("MutationError")]
public interface IMutationError;

/// <summary>One field the caller sent that was refused, and why.</summary>
public sealed record FieldError(string Field, IReadOnlyList<string> Messages);

/// <summary>The input was malformed; <see cref="FieldErrors"/> says where.</summary>
public sealed record ValidationError(string Message, IReadOnlyList<FieldError> FieldErrors)
    : ICallerError, IMutationError;

/// <summary>
/// The input is well formed, but a rule refuses it. Sending the same input again gets the same answer.
/// </summary>
public sealed record RuleViolationError(string Message) : ICallerError, IMutationError;

/// <summary>Something the input names does not exist.</summary>
public sealed record NotFoundError(string Message) : ICallerError, IMutationError;

/// <summary>Someone else changed it first. Read it again, then send the change again.</summary>
public sealed record ConcurrencyError(string Message) : ICallerError, IMutationError;

/// <summary>What a mutation that returns only an id answers: the id, or why it was refused.</summary>
public sealed record IdPayload(Guid? Id, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static IdPayload Of(Guid id) => new(id, []);

    internal static IdPayload Of(Guid? id) => new(id, []);

    internal static IdPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

/// <summary>How many things a mutation acted on, or why it was refused.</summary>
public sealed record CountPayload(int? Count, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static CountPayload Of(int count) => new(count, []);

    internal static CountPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}

internal static class MutationPayload
{
    /// <summary>
    /// Resolves a mutation into its payload. The refusals a caller acts on become the payload's errors; any other
    /// exception is thrown, so the error filter answers it as a GraphQL error.
    /// </summary>
    public static async Task<TPayload> RunAsync<TValue, TPayload>(
        HostErrorMappings host,
        Func<Task<TValue>> resolve,
        Func<TValue, TPayload> of,
        Func<IReadOnlyList<IMutationError>, TPayload> refused)
    {
        try
        {
            return of(await resolve());
        }
        catch (ValidationException validation)
        {
            return refused(
            [
                new ValidationError(
                    validation.Message,
                    [.. validation.Errors.Select(field => new FieldError(field.Key, field.Value))])
            ]);
        }
        catch (RuleViolationException violation)
        {
            return refused([new RuleViolationError(violation.Message)]);
        }
        catch (NotFoundException notFound)
        {
            return refused([new NotFoundError(notFound.Message)]);
        }
        catch (StaleConcurrencyTokenException stale)
        {
            return refused([new ConcurrencyError(stale.Message)]);
        }
        // EF Core's concurrency failure, which this project cannot name: the host maps it (see ADR008).
        catch (Exception race) when (host.Map(race) is { Code: OrchestratorErrorFilter.PreconditionFailed } lost)
        {
            return refused([new ConcurrencyError(lost.Message)]);
        }
    }
}
