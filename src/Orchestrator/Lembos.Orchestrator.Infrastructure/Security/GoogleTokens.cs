using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Http;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;
using IHttpClientFactory = System.Net.Http.IHttpClientFactory;

namespace Lembos.Orchestrator.Infrastructure.Security;

internal sealed record GoogleToken(string AccessToken, DateTimeOffset ExpiresAt);

/// <summary>
/// Google's access tokens as the Orchestrator asks for them: a service account's key exchanged for one, and an account
/// impersonated as the Orchestrator's own Google identity. Neither the key nor the Orchestrator's identity leaves here.
/// </summary>
/// <remarks>
/// Both last an hour, which is the most Google gives unless an organisation policy allows more.
/// </remarks>
internal sealed class GoogleTokens(IHttpClientFactory clients, IGoogleIdentity own, TimeProvider clock)
{
    /// <summary>Every Google Cloud API: the account's roles decide what a token may do, not its scope.</summary>
    public const string CloudPlatformScope = "https://www.googleapis.com/auth/cloud-platform";

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>A token for the key's account, signed here and exchanged at the identity's token endpoint.</summary>
    public async Task<GoogleToken> FromKeyAsync(GcpServiceAccountKeyIdentity identity, string? keyFile, CancellationToken ct)
    {
        var key = KeyFileOf(keyFile, identity);
        ServiceAccountCredential credential;

        try
        {
            credential = new ServiceAccountCredential(
                new ServiceAccountCredential.Initializer(key.ServiceAccount, identity.TokenUrl)
                {
                    Scopes = [CloudPlatformScope],
                    KeyId = key.PrivateKeyId,
                    HttpClientFactory = new ThroughNamedClient(clients)
                }.FromPrivateKey(key.PrivateKey));
        }
        catch (Exception unreadable) when (unreadable is ArgumentException or CryptographicException or FormatException)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Misconfigured,
                $"The key file's private_key is not a key Google could have issued for {key.ServiceAccount}.");
        }

        try
        {
            await credential.RequestAccessTokenAsync(ct);
        }
        catch (TokenResponseException refused)
        {
            // Google's error_description names the cause — a deleted key, a disabled account — and carries no secret.
            throw new CredentialRefusedException(
                refused.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                    ? VerificationStatus.Unauthorized
                    : VerificationStatus.Misconfigured,
                $"Google refused the key of {key.ServiceAccount}: "
                + (refused.Error?.ErrorDescription ?? refused.Error?.Error ?? refused.Message));
        }
        catch (HttpRequestException unanswered)
        {
            throw new CredentialRefusedException(VerificationStatus.Unreachable, $"Google did not answer: {unanswered.Message}");
        }

        var issued = credential.Token;

        return new GoogleToken(
            issued.AccessToken,
            issued.ExpiresInSeconds is { } seconds ? clock.GetUtcNow().AddSeconds(seconds) : clock.GetUtcNow().Add(Lifetime));
    }

    /// <summary>
    /// A token for the account an impersonation credential names, issued to the Orchestrator's own Google identity by
    /// IAM Credentials. An emulator issues an emulated account's token to anybody who asks.
    /// </summary>
    public async Task<GoogleToken> ImpersonateAsync(GcpImpersonationIdentity identity, CancellationToken ct)
    {
        var client = clients.CreateClient(CredentialBroker.HttpClientName);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{identity.CredentialsUrl}/v1/projects/-/serviceAccounts/{Uri.EscapeDataString(identity.ServiceAccount)}:generateAccessToken")
        {
            Content = JsonContent.Create(new GenerateAccessToken(
                [CloudPlatformScope], $"{Lifetime.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s"))
        };

        if (identity.EmulatorUrl is null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await own.TokenAsync(ct));

        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException unanswered)
        {
            throw new CredentialRefusedException(VerificationStatus.Unreachable, $"Google did not answer: {unanswered.Message}");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new CredentialRefusedException(StatusOf(response.StatusCode), Impersonation(identity, response.StatusCode, body));

            var token = JsonSerializer.Deserialize<GeneratedAccessToken>(body);

            return token?.AccessToken is { Length: > 0 } accessToken
                ? new GoogleToken(accessToken, token.ExpireTime ?? clock.GetUtcNow().Add(Lifetime))
                : throw new CredentialRefusedException(VerificationStatus.Misconfigured, "Google answered with no token.");
        }
    }

    /// <summary>
    /// The key a service account key credential holds. It is refused when it is not a key or is another account's, so a
    /// rotation that pasted the wrong file is found before Google is asked.
    /// </summary>
    private static GcpServiceAccountKey KeyFileOf(string? held, GcpServiceAccountKeyIdentity identity)
    {
        GcpServiceAccountKey key;

        try
        {
            key = GcpServiceAccountKey.Read(held);
        }
        catch (OrchestratorDomainException unreadable)
        {
            throw new CredentialRefusedException(VerificationStatus.Misconfigured, unreadable.Message);
        }

        return string.Equals(key.ServiceAccount, identity.ServiceAccount, StringComparison.OrdinalIgnoreCase)
            ? key
            : throw new CredentialRefusedException(
                VerificationStatus.Misconfigured,
                $"The key held is for {key.ServiceAccount}, and the credential names {identity.ServiceAccount}. Rotate it with a "
                + $"key of {identity.ServiceAccount}.");
    }

    private static VerificationStatus StatusOf(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => VerificationStatus.Unauthorized,
        HttpStatusCode.NotFound => VerificationStatus.Misconfigured,
        _ => VerificationStatus.Misconfigured
    };

    /// <summary>Why an impersonation was refused, and what to change when Google's answer says it.</summary>
    private static string Impersonation(GcpImpersonationIdentity identity, HttpStatusCode status, string body)
    {
        var said = GoogleError(body) is { } message ? $": {message}" : $" ({(int)status})";

        return status switch
        {
            HttpStatusCode.Forbidden =>
                $"The Orchestrator's own Google identity may not impersonate {identity.ServiceAccount}{said}. Give it Service "
                + "Account Token Creator on that account.",
            HttpStatusCode.NotFound => $"Google knows no service account {identity.ServiceAccount}{said}.",
            _ => $"Google refused to impersonate {identity.ServiceAccount}{said}."
        };
    }

    /// <summary>Google's error message, which names the cause and carries no secret. Null when there is none.</summary>
    private static string? GoogleError(string body)
    {
        try
        {
            using var read = JsonDocument.Parse(body);
            return read.RootElement.TryGetProperty("error", out var error)
                   && error.ValueKind == JsonValueKind.Object
                   && error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                ? message.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record GenerateAccessToken(
        [property: JsonPropertyName("scope")] IReadOnlyList<string> Scope,
        [property: JsonPropertyName("lifetime")] string Lifetime);

    private sealed record GeneratedAccessToken(
        [property: JsonPropertyName("accessToken")] string? AccessToken,
        [property: JsonPropertyName("expireTime")] DateTimeOffset? ExpireTime);

    /// <summary>
    /// Sends Google's own HTTP through this process's named client, so it is configured, observed and, in tests,
    /// answered like every other call the broker makes.
    /// </summary>
    private sealed class ThroughNamedClient(IHttpClientFactory clients) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) =>
            new Forward(clients.CreateClient(CredentialBroker.HttpClientName));
    }

    /// <summary>
    /// Sends a copy: Google's own client has already marked the request sent, and a client refuses to send one twice.
    /// </summary>
    private sealed class Forward(HttpClient client) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = request.Content, Version = request.Version };

            foreach (var (name, values) in request.Headers)
                copy.Headers.TryAddWithoutValidation(name, values);

            return client.SendAsync(copy, cancellationToken);
        }
    }
}

/// <summary>The Orchestrator's own Google identity: what it impersonates a service account as.</summary>
internal interface IGoogleIdentity
{
    /// <summary>A token for the identity, or a refusal saying the Orchestrator runs with none.</summary>
    Task<string> TokenAsync(CancellationToken ct);
}

/// <summary>
/// The identity Google's client libraries find the standard way: the service account a Compute Engine or GKE workload
/// runs as, or what <c>GOOGLE_APPLICATION_CREDENTIALS</c> names.
/// </summary>
internal sealed class ApplicationDefaultGoogleIdentity : IGoogleIdentity
{
    public async Task<string> TokenAsync(CancellationToken ct)
    {
        GoogleCredential credential;

        try
        {
            credential = await GoogleCredential.GetApplicationDefaultAsync(ct);
        }
        catch (InvalidOperationException none)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Unreachable,
                "The Orchestrator has no Google identity of its own to impersonate a service account as "
                + $"({none.Message.Split('\n')[0].Trim()}). Run it on Google Cloud with a service account, or point "
                + "GOOGLE_APPLICATION_CREDENTIALS at one.");
        }

        try
        {
            return await ((ITokenAccess)credential.CreateScoped(GoogleTokens.CloudPlatformScope))
                .GetAccessTokenForRequestAsync(cancellationToken: ct);
        }
        catch (TokenResponseException refused)
        {
            throw new CredentialRefusedException(
                VerificationStatus.Unauthorized,
                $"Google refused the Orchestrator's own identity a token: {refused.Error?.ErrorDescription ?? refused.Message}");
        }
    }
}
