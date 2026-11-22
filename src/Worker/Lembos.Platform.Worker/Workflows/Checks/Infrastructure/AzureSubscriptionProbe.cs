using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using VerificationStatus = Lembos.Core.Infrastructure.VerificationStatus;

namespace Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

/// <summary>
/// Whether a run's sign-in reaches the subscription a target names: a token for Resource Manager, then the subscription
/// read with it (ADR018).
/// </summary>
internal static class AzureSubscriptionProbe
{
    private const string ApiVersion = "2022-12-01";

    /// <param name="resourceManager">The Resource Manager of the subscription's cloud, or its emulator.</param>
    public static async Task<ProbeResult> CheckAsync(
        HttpClient client,
        TokenCredential credential,
        string who,
        string resourceManager,
        string subscriptionId,
        CancellationToken ct)
    {
        AccessToken token;

        try
        {
            token = await credential.GetTokenAsync(new TokenRequestContext([AzureSignIn.ScopeOf(resourceManager)]), ct);
        }
        catch (CredentialUnavailableException unavailable)
        {
            return new ProbeResult(
                VerificationStatus.Unreachable,
                $"{Capitalized(who)} could not be signed in on this worker ({AzureSignIn.FirstLine(unavailable.Message)}).");
        }
        catch (AuthenticationFailedException failed)
        {
            return new ProbeResult(
                VerificationStatus.Unauthorized, $"Entra would not sign in {who}: {AzureSignIn.FirstLine(failed.Message)}");
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"{resourceManager.TrimEnd('/')}/subscriptions/{subscriptionId}?api-version={ApiVersion}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            request.Headers.Accept.ParseAdd("application/json");

            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                return new ProbeResult(
                    VerificationStatus.Unauthorized,
                    $"{Capitalized(who)} signed in, and has no role on subscription {subscriptionId}{Said(body)}. Give it "
                    + "one there — Reader at the least.");
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new ProbeResult(
                    VerificationStatus.Misconfigured,
                    $"{Capitalized(who)} signed in, and sees no subscription {subscriptionId} in its tenant{Said(body)}.");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ProbeResult(
                    VerificationStatus.Misconfigured,
                    $"{resourceManager} answered {(int)response.StatusCode}{Said(body)}, which is not a subscription.");
            }

            using var read = JsonDocument.Parse(body);
            var name = Text(read.RootElement, "displayName") ?? subscriptionId;
            var state = Text(read.RootElement, "state");

            return string.Equals(state, "Enabled", StringComparison.OrdinalIgnoreCase) || state is null
                ? new ProbeResult(VerificationStatus.Reachable, $"Azure let {who} into the subscription {name}.")
                : new ProbeResult(
                    VerificationStatus.Misconfigured,
                    $"Azure let {who} into the subscription {name}, which is {state}: it accepts no new resources.");
        }
        catch (Exception error) when (Probes.IsUnreachable(error, ct))
        {
            return new ProbeResult(VerificationStatus.Unreachable, $"{resourceManager} did not answer: {Probes.Innermost(error)}");
        }
    }

    /// <summary>Resource Manager's error code, as <c> (AuthorizationFailed)</c>; empty where it gave none.</summary>
    private static string Said(string body)
    {
        try
        {
            using var read = JsonDocument.Parse(body);
            return read.RootElement.TryGetProperty("error", out var error) && Text(error, "code") is { } code
                ? $" ({code})"
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
