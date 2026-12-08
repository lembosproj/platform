using Lembos.Orchestrator.GraphQL.Client.Internal;
using StrawberryShake;

namespace Lembos.Platform.Worker.Hosting;

/// <summary>Reads a mutation's payload the way the Worker reads every other answer from the Orchestrator.</summary>
/// <remarks>
/// A mutation's refusal comes in its payload rather than as a GraphQL error (ADR009). It is thrown as the same
/// <see cref="GraphQLClientException"/> a GraphQL error becomes, with the code the Orchestrator gives that refusal as a
/// GraphQL error, so a caller that tells a lost race or a refusal by its code reads both in the same way.
/// </remarks>
internal static class PayloadResults
{
    /// <summary>Throws the result's GraphQL errors, or else the first refusal in its payload.</summary>
    /// <param name="payload">The mutation's payload in the result, such as <c>data => data.RecordApply</c>.</param>
    /// <returns>The result, for a caller that reads it next.</returns>
    public static IOperationResult<TData> EnsureNoErrors<TData>(
        this IOperationResult<TData> result, Func<TData, IPayloadErrors?> payload)
        where TData : class =>
        Ensured(result, data => payload(data)?.Errors);

    /// <inheritdoc cref="EnsureNoErrors{TData}(IOperationResult{TData}, Func{TData, IPayloadErrors})"/>
    public static IOperationResult<TData> EnsureNoErrors<TData>(
        this IOperationResult<TData> result, Func<TData, IInternalPayloadErrors?> payload)
        where TData : class =>
        Ensured(result, data => payload(data)?.Errors);

    /// <summary>
    /// The result's GraphQL errors, or else the refusals in its payload, as one list, for a caller that logs them and
    /// continues.
    /// </summary>
    public static IReadOnlyList<IClientError> Refusals<TData>(
        this IOperationResult<TData> result, Func<TData, IPayloadErrors?> payload)
        where TData : class =>
        RefusalsOf(result, data => payload(data)?.Errors);

    /// <inheritdoc cref="Refusals{TData}(IOperationResult{TData}, Func{TData, IPayloadErrors})"/>
    public static IReadOnlyList<IClientError> Refusals<TData>(
        this IOperationResult<TData> result, Func<TData, IInternalPayloadErrors?> payload)
        where TData : class =>
        RefusalsOf(result, data => payload(data)?.Errors);

    private static IOperationResult<TData> Ensured<TData>(
        IOperationResult<TData> result, Func<TData, IEnumerable<object>?> errors)
        where TData : class
    {
        if (RefusalsOf(result, errors) is { Count: > 0 } refusals)
            throw new GraphQLClientException(refusals);

        return result;
    }

    private static IReadOnlyList<IClientError> RefusalsOf<TData>(
        IOperationResult<TData> result, Func<TData, IEnumerable<object>?> errors)
        where TData : class
    {
        if (result.Errors is { Count: > 0 } graphQLErrors)
            return graphQLErrors;

        return result.Data is { } data && errors(data) is { } answered
            ? [.. answered.OfType<IErrorMessage>().Select(refusal => new ClientError(refusal.Message, CodeOf(refusal.__typename)))]
            : [];
    }

    /// <summary>The code the Orchestrator's error filter gives the same refusal when it is a GraphQL error.</summary>
    private static string? CodeOf(string type) => type switch
    {
        "ValidationError" => "VALIDATION",
        "RuleViolationError" => "CONFLICT",
        "NotFoundError" => "NOT_FOUND",
        "ConcurrencyError" => "PRECONDITION_FAILED",
        _ => null
    };
}
