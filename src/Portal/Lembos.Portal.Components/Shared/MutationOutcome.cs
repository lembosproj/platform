using System.Runtime.CompilerServices;
using System.Text.Json;
using Lembos.Orchestrator.GraphQL.Client;
using StrawberryShake;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What happened when a command was sent: succeeded, or refused and why.
/// </summary>
/// <remarks>
/// A refusal comes as a typed error in the mutation's payload, or, for a refusal of the request itself, as a GraphQL
/// error with a code. Both carry a message written for a caller. A refusal is an ordinary outcome rather than an
/// exception: a policy that declines a change is the guardrail working. This record carries either one in the shape a
/// form needs: one message to show, and the per-field errors bound to the fields that caused them.
/// <para>
/// The distinction the codes preserve is the one that decides what the reader should do next.
/// <c>VALIDATION</c> means fix a field. <c>CONFLICT</c> means the request was well formed and the domain
/// refused it, so retrying it unchanged will be refused again. <c>PRECONDITION_FAILED</c> means somebody
/// else changed the thing first and re-reading then retrying will work. Collapsing those into "something
/// went wrong" throws away the only part that says what to do.
/// </para>
/// </remarks>
public sealed record MutationOutcome(
    bool Succeeded,
    string? Message = null,
    string? Code = null,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null)
{
    public static MutationOutcome Ok { get; } = new(true);

    /// <summary>
    /// A refusal the form worked out for itself, before sending anything.
    /// </summary>
    /// <remarks>
    /// Carries the same <c>VALIDATION</c> code that the server would use, so the form renders it exactly as it renders
    /// the server's answer. A reader should not be able to tell which end refused them. A second presentation for
    /// problems caught locally would be a second thing to keep consistent.
    /// <para>
    /// This never replaces the server's own validation. It only avoids a round trip whose answer is already
    /// visible on screen.
    /// </para>
    /// </remarks>
    public static MutationOutcome Refused(IReadOnlyDictionary<string, string[]> fieldErrors) =>
        new(Succeeded: false, Message: null, Code: "VALIDATION", FieldErrors: fieldErrors);

    /// <summary>
    /// True when the refusal names fields, so the form can point at them instead of showing one general message.
    /// </summary>
    public bool HasFieldErrors => FieldErrors is { Count: > 0 };

    /// <summary>
    /// Whether the top-level message should be shown as well as the field errors.
    /// </summary>
    /// <remarks>
    /// It should not be shown when every part of the refusal is already attached to a field. The sentence "one or more
    /// validation errors occurred" above three fields that each say what is wrong with them adds nothing. It looks like
    /// a second, vaguer failure.
    /// </remarks>
    public bool ShowsMessage => !Succeeded && !HasFieldErrors && Message is { Length: > 0 };

    /// <summary>Reads a command's result and keeps everything the server returned about it.</summary>
    /// <remarks>
    /// A refusal the caller acts on comes in the mutation's payload (see ADR009); one about the request itself, such
    /// as a missing permission, is still a GraphQL error. Both keep the codes the forms already show, so a form reads
    /// a refusal the same way wherever it came from.
    /// </remarks>
    /// <param name="payload">The mutation's payload in the result, such as <c>data => data.CreateApi</c>.</param>
    public static MutationOutcome From<TData>(IOperationResult<TData> result, Func<TData, IPayloadErrors?> payload)
        where TData : class
    {
        if (result.IsErrorResult() || result.Data is null)
            return FromGraphQLError(result);

        if (payload(result.Data)?.Errors.OfType<IErrorMessage>().FirstOrDefault() is not { } refusal)
            return Ok;

        var fieldErrors = (refusal as IValidationErrorFields)?.FieldErrors
            .Cast<IFieldErrorFields>()
            .Where(field => field.Messages.Count > 0)
            .ToDictionary(field => field.Field, field => field.Messages.ToArray(), StringComparer.OrdinalIgnoreCase);

        return new MutationOutcome(
            Succeeded: false,
            Message: refusal.Message,
            Code: refusal.__typename switch
            {
                "ValidationError" => "VALIDATION",
                "RuleViolationError" => "CONFLICT",
                "NotFoundError" => "NOT_FOUND",
                "ConcurrencyError" => "PRECONDITION_FAILED",
                _ => null
            },
            FieldErrors: fieldErrors is { Count: > 0 } ? fieldErrors : null);
    }

    private static MutationOutcome FromGraphQLError<TData>(IOperationResult<TData> result) where TData : class
    {
        if (!result.IsErrorResult())
            return Ok;

        var error = result.Errors[0];

        return new MutationOutcome(
            Succeeded: false,
            Message: error.Message,
            Code: error.Code,
            FieldErrors: ReadFieldErrors(error));
    }

    /// <summary>
    /// Pulls the per-field errors out of a GraphQL error's extensions.
    /// </summary>
    /// <remarks>
    /// Only a GraphQL error comes here, such as a query's validation failure; a mutation's arrive as the payload's
    /// <c>fieldErrors</c>. The error filter sets them as a dictionary of field name to messages. By the time they
    /// arrive here, they have been through JSON and the client's own deserialisation, which keeps them as <see
    /// cref="JsonElement"/> rather than as the dictionary that was sent. Both shapes are handled, because which one
    /// arrives is a detail of the client library, not of the contract. A form that understood only one of them would
    /// show the reader "one or more validation errors occurred" over fields that each knew exactly what was wrong with
    /// them.
    /// <para>
    /// The errors are read defensively throughout. If the form threw while parsing an error, the reader would get a
    /// crash they cannot act on instead of a refusal they can act on.
    /// </para>
    /// </remarks>
    private static IReadOnlyDictionary<string, string[]>? ReadFieldErrors(IClientError error)
    {
        if (error.Extensions?.TryGetValue("errors", out var raw) is not true || raw is null)
            return null;

        var parsed = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        switch (raw)
        {
            case JsonElement { ValueKind: JsonValueKind.Object } json:
                foreach (var field in json.EnumerateObject())
                {
                    var messages = ReadMessages(field.Value);

                    if (messages.Length > 0)
                        parsed[field.Name] = messages;
                }

                break;

            case IEnumerable<KeyValuePair<string, object?>> fields:
                foreach (var (field, value) in fields)
                {
                    var messages = ReadMessages(value);

                    if (messages.Length > 0)
                        parsed[field] = messages;
                }

                break;
        }

        return parsed.Count > 0 ? parsed : null;
    }

    /// <summary>One field's messages, from whichever shape the value arrived in.</summary>
    private static string[] ReadMessages(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Array =>
            [
                .. value.EnumerateArray()
                    .Select(message => message.ToString())
                    .Where(message => message.Length > 0)
            ],
            JsonValueKind.String => value.GetString() is { Length: > 0 } single ? [single] : [],
            JsonValueKind.Null or JsonValueKind.Undefined => [],
            _ => [value.ToString()]
        };

    private static string[] ReadMessages(object? value) =>
        value switch
        {
            JsonElement json => ReadMessages(json),
            string single => single.Length > 0 ? [single] : [],
            IEnumerable<object?> many =>
            [
                .. many
                    .Select(message => message?.ToString() ?? string.Empty)
                    .Where(message => message.Length > 0)
            ],
            null => [],
            _ => value.ToString() is { Length: > 0 } text ? [text] : []
        };
}

/// <summary>Reading a single field's refusal, for binding to the control that caused it.</summary>
public static class FieldErrorExtensions
{
    extension(IReadOnlyDictionary<string, string[]>? errors)
    {
        /// <summary>Whether this field was refused.</summary>
        public bool Has(string field) => errors?.ContainsKey(field) is true;

        /// <summary>
        /// The first message for a field, which is what a control has room for.
        /// </summary>
        /// <remarks>
        /// First rather than joined. A field with three refusals shows one sentence, the reader fixes it, and the next
        /// attempt tells them the next thing. Three sentences joined under one input make a paragraph that nobody
        /// finishes reading.
        /// </remarks>
        public string? First(string field) =>
            errors is not null && errors.TryGetValue(field, out var messages) && messages.Length > 0
                ? messages[0]
                : null;

        /// <summary>
        /// The id of the field's refusal as it is drawn, for the control's <c>ErrorId</c>: the control names it in
        /// <c>aria-describedby</c>, so a screen reader reads the refusal with the field (WCAG 3.3.1). MudBlazor ties the
        /// two only when given an id. Each outcome's errors are a new dictionary, so its identity keeps two forms apart.
        /// </summary>
        public string IdOf(string field) => $"refusal-{RuntimeHelpers.GetHashCode(errors)}-{field}";
    }
}
