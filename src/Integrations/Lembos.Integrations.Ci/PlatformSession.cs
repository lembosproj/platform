using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Identity.Client;
using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.Extensions.DependencyInjection;
using StrawberryShake;

namespace Lembos.Integrations.Ci;

/// <summary>The platform, signed in to as the pipeline's service account, for one run.</summary>
internal sealed class PlatformSession : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    private PlatformSession(ServiceProvider services)
    {
        _services = services;
        Orchestrator = services.GetRequiredService<IOrchestratorClient>();
    }

    public IOrchestratorClient Orchestrator { get; }

    public static async Task<PlatformSession> OpenAsync(
        PlatformConnection connection,
        HttpMessageHandler? transport,
        CancellationToken cancellationToken)
    {
        using var identity = transport is null ? new HttpClient() : new HttpClient(transport, disposeHandler: false);
        var token = await SignInAsync(new TokenClient(identity, connection.IdentityUrl), connection, cancellationToken);

        return new PlatformSession(new ServiceCollection()
            .AddOrchestratorGraphQLClient(connection.OrchestratorUrl.AbsoluteUri, builder =>
            {
                builder.ConfigureHttpClient(client =>
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token));
                if (transport is not null)
                    builder.ConfigurePrimaryHttpMessageHandler(() => transport);
            })
            .BuildServiceProvider());
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    /// <summary>One token for the run, asked for once and never renewed.</summary>
    /// <remarks>
    /// A run makes a few calls, and the token endpoint limits requests per client id. A retry loop here would let one
    /// misconfigured job use up the budget of every job that shares the account.
    /// </remarks>
    private static async Task<string> SignInAsync(
        TokenClient identity,
        PlatformConnection connection,
        CancellationToken cancellationToken)
    {
        TokenResponse response;
        try
        {
            response = await identity.RequestAsync(
                ClientCredential.Key(connection.ClientId, connection.Key),
                TokenGrant.ClientCredentials(TokenGrant.PlatformScope),
                cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new PipelineFailure($"Could not reach the Identity Server at {connection.IdentityUrl}: {exception.Message}");
        }

        if (response.Issued)
            return response.AccessToken!;

        if (response.Status is HttpStatusCode.TooManyRequests)
            throw new PipelineFailure(
                $"The Identity Server refused the token request for '{connection.ClientId}': too many requests. Its "
                + "budget is per client id and per address, so jobs sharing this account are spending it too"
                + (response.RetryAfter is { } wait ? $"; retry after {wait.TotalSeconds:0}s." : "."));

        throw new PipelineFailure(
            $"The Identity Server refused the token request for '{connection.ClientId}' "
            + $"({(int)response.Status}): {response.Describe()}");
    }

    // Every error's text, as the platform wrote it: a validation failure names the field, a refusal names the
    // permission or the group the account does not reach, and either is what a team needs to fix its setup.
    public static void ThrowOnErrors(IOperationResult result, string summary)
    {
        if (result.Errors.Count == 0)
            return;

        throw new PipelineFailure(summary, [.. result.Errors.SelectMany(Describe)]);
    }

    // A refusal the caller can act on comes in the mutation's payload. A refusal of the request itself, such as a
    // missing permission, is still a GraphQL error.
    public static void ThrowOnRefusal(IPayloadErrors? payload, string summary)
    {
        if (payload?.Errors.OfType<IErrorMessage>().ToList() is not { Count: > 0 } refusals)
            return;

        throw new PipelineFailure(summary, [.. refusals.SelectMany(Describe)]);
    }

    private static IEnumerable<string> Describe(IErrorMessage refusal)
    {
        var code = refusal.__typename switch
        {
            "ValidationError" => "VALIDATION",
            "RuleViolationError" => "CONFLICT",
            "NotFoundError" => "NOT_FOUND",
            "ConcurrencyError" => "PRECONDITION_FAILED",
            _ => refusal.__typename
        };
        yield return $"{refusal.Message} [{code}]";

        if (refusal is not IValidationErrorFields validation)
            yield break;

        foreach (var field in validation.FieldErrors.Cast<IFieldErrorFields>())
        {
            foreach (var message in field.Messages)
                yield return $"{field.Field}: {message}";
        }
    }

    private static IEnumerable<string> Describe(IClientError error)
    {
        var code = error.Code ?? (error.Extensions?.TryGetValue("code", out var value) == true ? value as string : null);
        var transport = error.Exception is HttpRequestException http ? $" ({http.Message})" : string.Empty;
        yield return code is null ? $"{error.Message}{transport}" : $"{error.Message}{transport} [{code}]";

        foreach (var (field, message) in FieldErrors(error))
            yield return $"{field}: {message}";
    }

    // A validation refusal's message is only "one or more validation errors occurred"; which input was wrong is in
    // the per-field errors beside it. They arrive as JSON or as a dictionary depending on the client's
    // deserialisation, as the Portal's MutationOutcome also finds.
    private static IEnumerable<(string Field, string Message)> FieldErrors(IClientError error)
    {
        if (error.Extensions?.TryGetValue("errors", out var raw) is not true)
            return [];

        return raw switch
        {
            JsonElement { ValueKind: JsonValueKind.Object } json =>
                [.. json.EnumerateObject().SelectMany(field => Messages(field.Value).Select(message => (field.Name, message)))],
            IEnumerable<KeyValuePair<string, object?>> fields =>
                [.. fields.SelectMany(field => Messages(field.Value).Select(message => (field.Key, message)))],
            _ => []
        };
    }

    private static IEnumerable<string> Messages(object? value) => value switch
    {
        string message => [message],
        JsonElement { ValueKind: JsonValueKind.String } json => [json.GetString()!],
        JsonElement { ValueKind: JsonValueKind.Array } json => json.EnumerateArray().SelectMany(item => Messages(item)),
        IEnumerable<object?> items => items.SelectMany(Messages),
        _ => []
    };
}
