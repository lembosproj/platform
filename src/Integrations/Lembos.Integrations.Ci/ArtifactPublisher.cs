using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Identity.Client;
using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.Extensions.DependencyInjection;
using StrawberryShake;

namespace Lembos.Integrations.Ci;

/// <summary>What the platform answered: the artifact it holds for the build, new or already registered.</summary>
internal sealed record PublishedArtifact(Guid Id, string Coordinate, string Component, DateTimeOffset PublishedAt);

/// <summary>Signs in as the pipeline's service account and registers one build.</summary>
internal static class ArtifactPublisher
{
    public static async Task<PublishedArtifact> PublishAsync(
        PlatformConnection connection,
        ArtifactPublication publication,
        HttpMessageHandler? transport,
        CancellationToken cancellationToken)
    {
        using var identity = transport is null ? new HttpClient() : new HttpClient(transport, disposeHandler: false);
        var token = await SignInAsync(new TokenClient(identity, connection.IdentityUrl), connection, cancellationToken);

        await using var services = new ServiceCollection()
            .AddOrchestratorGraphQLClient(connection.OrchestratorUrl.AbsoluteUri, builder =>
            {
                builder.ConfigureHttpClient(client =>
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token));
                if (transport is not null)
                    builder.ConfigurePrimaryHttpMessageHandler(() => transport);
            })
            .BuildServiceProvider();

        var orchestrator = services.GetRequiredService<IOrchestratorClient>();

        var componentId = publication.ComponentId
                          ?? await ResolveComponentAsync(orchestrator, publication.Component, cancellationToken);

        var result = await orchestrator.PublishPipelineArtifact.ExecuteAsync(
            new PublishArtifactInput
            {
                ComponentId = componentId,
                Repository = publication.Repository,
                Digest = publication.Digest,
                Tag = publication.Tag,
                Provenance = new ArtifactProvenanceInput
                {
                    SourceRepository = publication.SourceRepository,
                    SourceCommit = publication.SourceCommit,
                    SourceRef = publication.SourceRef,
                    BuildRef = publication.BuildRef,
                    SignatureRef = publication.SignatureRef,
                    SbomRef = publication.SbomRef
                }
            },
            cancellationToken);

        var refused = $"The platform refused to register {publication.Repository}@{publication.Digest}";
        ThrowOnErrors(result, refused);
        ThrowOnRefusal(result.Data?.PublishArtifact, refused);

        var artifact = result.Data?.PublishArtifact.Artifact
                       ?? throw new PipelineFailure("The platform registered the artifact but returned nothing to read.");

        return new PublishedArtifact(
            artifact.Id, artifact.Coordinate, artifact.Component?.QualifiedName ?? publication.Component,
            artifact.PublishedAt);
    }

    /// <summary>One token for the run, asked for once and never renewed.</summary>
    /// <remarks>
    /// A run makes two calls, and the token endpoint limits requests per client id. A retry loop here would let one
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

    private static async Task<Guid> ResolveComponentAsync(
        IOrchestratorClient orchestrator,
        string name,
        CancellationToken cancellationToken)
    {
        var result = await orchestrator.ResolvePipelineComponent.ExecuteAsync(name, cancellationToken);
        ThrowOnErrors(result, $"The platform could not look up component '{name}'");

        return result.Data?.ComponentByName?.Id
               ?? throw new PipelineFailure(
                   $"No component is named '{name}'. Use the qualified name the Portal shows, such as "
                   + "'ordering/order-api', or the component's id.");
    }

    // Every error's text, as the platform wrote it: a validation failure names the field, a refusal names the
    // permission or the group the account does not reach, and either is what a team needs to fix its setup.
    private static void ThrowOnErrors(IOperationResult result, string summary)
    {
        if (result.Errors.Count == 0)
            return;

        throw new PipelineFailure(summary, [.. result.Errors.SelectMany(Describe)]);
    }

    // A refusal the caller can act on comes in the mutation's payload. A refusal of the request itself, such as a
    // missing permission, is still a GraphQL error.
    private static void ThrowOnRefusal(IPayloadErrors? payload, string summary)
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
