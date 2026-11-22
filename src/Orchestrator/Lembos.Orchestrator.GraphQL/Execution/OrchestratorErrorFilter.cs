using HotChocolate.Execution;
using Lembos.Orchestrator.Application.Exceptions;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.GraphQL.Execution;

/// <summary>What a caller is told about an exception: a stable code and a message safe to return.</summary>
public sealed record ErrorMapping(string Code, string Message);

/// <summary>
/// The one place an exception becomes something a caller can act on. The codes follow ADR009's table.
/// </summary>
/// <remarks>
/// The host supplies the mapping for a lost concurrency race, because EF Core throws it and this project does not
/// reference a persistence library. An unrecognised exception's message can hold anything, such as a connection
/// string, so it is logged and never returned.
/// </remarks>
internal sealed class OrchestratorErrorFilter(
    ILogger<OrchestratorErrorFilter> logger,
    HostErrorMappings hostMappings) : IErrorFilter
{
    internal const string Validation = "VALIDATION";
    internal const string Unauthenticated = "UNAUTHENTICATED";
    internal const string Forbidden = "FORBIDDEN";
    internal const string NotFound = "NOT_FOUND";
    internal const string Conflict = "CONFLICT";
    internal const string PreconditionFailed = "PRECONDITION_FAILED";
    internal const string RateLimited = "RATE_LIMITED";
    internal const string Unexpected = "UNEXPECTED";

    /// <summary>Seconds until a spent window has room again, beside <see cref="RateLimited"/>.</summary>
    internal const string RetryAfterExtension = "retryAfter";

    /// <summary>Reshapes the per-field errors into a value the response serialiser writes.</summary>
    /// <remarks>
    /// The serialiser writes an <c>IReadOnlyDictionary&lt;string, string[]&gt;</c> as its <c>ToString()</c> text. It
    /// recognises <c>Dictionary&lt;string, object?&gt;</c> with list values at every level, hence the cast on the
    /// messages.
    /// </remarks>
    private static Dictionary<string, object?> ToExtensionValue(IReadOnlyDictionary<string, string[]> errors) =>
        errors.ToDictionary(
            field => field.Key,
            field => (object?)field.Value.Cast<object?>().ToList());

    public IError OnError(IError error)
    {
        // No exception at all: a validation or execution error Hot Chocolate raised itself, which is already
        // safe to return and already carries its own code.
        if (error.Exception is not { } exception)
            return error;

        switch (exception)
        {
            case ValidationException validation:
                return error
                    .WithCode(Validation)
                    .WithMessage(validation.Message)
                    // Per-field errors as an extension, the way the problem document carried them: a form
                    // needs to know which field was refused, not just that something was.
                    .SetExtension("errors", ToExtensionValue(validation.Errors));

            case UnauthenticatedException:
                return error.WithCode(Unauthenticated).WithMessage("Not authenticated.");

            // The refusal's own message.
            //
            // These answered "Not permitted." uniformly, on the reasoning that naming the layer describes the
            // guardrails to whoever is probing them. That holds for *which layer* refused. It does not hold
            // for the reason, and collapsing the two left an authenticated caller looking at a screen with
            // the entity and its owning group on it, told only that something was not allowed — with no way
            // to tell "ask for a permission" from "ask the group that owns this" from "the directory owns
            // this field" from "a policy said no, here is which one".
            //
            // Every message thrown as a ForbiddenException is written for a caller and says what to do next:
            // which permission is required, that reach is missing and over what, that a field is directory
            // -managed, or a policy's own authored refusal. None of them says anything the caller could not
            // already read off the page they are standing on. The one thing still withheld is which of the
            // three layers spoke, which none of the messages names.
            case ForbiddenException forbidden:
                return error.WithCode(Forbidden).WithMessage(forbidden.Message);

            case NotFoundException notFound:
                return error.WithCode(NotFound).WithMessage(notFound.Message);

            case RuleViolationException violation:
                return error.WithCode(Conflict).WithMessage(violation.Message);

            // The same code the host gives a lost concurrency race: both mean somebody else's change came first,
            // and re-reading then deciding again is what works. Mapped here because, unlike the race, the
            // exception is this service's own (see ADR008).
            case StaleConcurrencyTokenException stale:
                return error.WithCode(PreconditionFailed).WithMessage(stale.Message);

            // A spent window, said with when it has room again: in the message for a person, and as a number for a
            // client that backs off on its own. Its own code because it is the one refusal where the same request
            // succeeds unchanged — later.
            case RateLimitedException limited:
                var refusal = error.WithCode(RateLimited).WithMessage(limited.Message);

                return limited.RetryAfterSeconds is { } seconds
                    ? refusal.SetExtension(RetryAfterExtension, seconds)
                    : refusal;
        }

        if (hostMappings.Map(exception) is { } mapped)
            return error.WithCode(mapped.Code).WithMessage(mapped.Message);

        logger.LogError(exception, "Unhandled exception resolving field {Path}.", error.Path?.ToString());

        return ErrorBuilder.FromError(error)
            .SetMessage("Unexpected error.")
            .SetCode(Unexpected)
            .SetException(null)
            .Build();
    }
}

/// <summary>
/// Exception mappings a host adds, for exceptions the schema layer cannot see. Empty by default, so a host
/// that adds none still gets every mapping above.
/// </summary>
public sealed class HostErrorMappings(Func<Exception, ErrorMapping?>? map = null)
{
    private readonly Func<Exception, ErrorMapping?> _map = map ?? (_ => null);

    internal ErrorMapping? Map(Exception exception) => _map(exception);
}
