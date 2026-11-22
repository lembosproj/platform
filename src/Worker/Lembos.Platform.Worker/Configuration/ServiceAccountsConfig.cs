using Lembos.Core.Authorization;
using Lembos.Core.Configuration;
using Lembos.Identity.Client;

namespace Lembos.Platform.Worker.Configuration;

/// <summary>
/// Where the Identity Server is, and the credential for each service account this host authenticates as.
/// </summary>
/// <remarks>
/// Each workflow family runs as its own service account, so its authority is that family's and not the union of all of
/// them. Only the credentials are here. The id, display name and roles of each account belong to the platform, so they
/// are declared once in <see cref="BuiltInServiceAccounts"/> and read from there by Identity, the Orchestrator and this
/// worker. An operator cannot make the three disagree. This matters because a wrong client id fails as
/// <c>invalid_client</c>, the same error as a wrong secret.
/// </remarks>
public sealed class ServiceAccountsConfig : IValidatableConfig
{
    public const string SectionName = "Identity";

    /// <summary>
    /// The Identity Server's origin. It is written as a service-discovery name and resolved to a concrete origin when
    /// this section is loaded, so composition can give it straight to an <c>HttpClient</c>.
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Scopes requested with every token. <c>platform</c> is what carries the API audiences.</summary>
    public List<string> Scopes { get; set; } = ["platform"];

    /// <summary>
    /// Client id to PKCS#8 PEM private key, keyed by the client ids in <see cref="BuiltInServiceAccounts"/>.
    /// </summary>
    /// <remarks>
    /// The account signs an assertion with the key and Identity verifies it with the public half, so no secret is
    /// shared. It is a map rather than a property per account, so a new worker adds one entry. The app host supplies
    /// the keys. The token endpoint reports a missing or wrong key as <c>invalid_client</c>, which looks like a wrong
    /// secret, so <c>AddQueueWorkers</c> names a missing entry and <see cref="Validate"/> names an unknown or
    /// unreadable one.
    /// </remarks>
    public Dictionary<string, string> Keys { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Resolves <see cref="Url"/> from a service-discovery name to the origin it points at, once.</summary>
    /// <param name="resolve">
    /// <c>IConfiguration.ResolveServiceUrl</c>. It is passed as a function because a configuration type that read
    /// configuration to finish binding itself would be circular.
    /// </param>
    public ServiceAccountsConfig Resolved(Func<string?, string?> resolve)
    {
        Url = resolve(Url) ?? Url;
        return this;
    }

    /// <summary>The private key for an account, or null when none was supplied.</summary>
    public string? PrivateKeyFor(BuiltInServiceAccount account) =>
        Keys.TryGetValue(account.ClientId, out var key) && !string.IsNullOrWhiteSpace(key)
            ? key
            : null;

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Url))
            yield return $"{SectionName}:Url is empty. There is no Identity Server to ask for a token.";

        if (Scopes is not { Count: > 0 })
        {
            yield return $"{SectionName}:Scopes is empty. Without 'platform' a token carries no audience "
                         + "and every API refuses it.";
        }

        // Checked here rather than where the token is requested, because a misspelled client id is accepted
        // by every layer between the two: the map binds, the worker finds no credential, and the flow ends at
        // an invalid_client that names the account nobody configured rather than the key that was typed wrong.
        foreach (var clientId in Keys.Keys)
        {
            if (BuiltInServiceAccounts.ForClient(clientId) is not { } account)
            {
                yield return $"{SectionName}:Keys:{clientId} names no known service account. The platform "
                             + $"ships {string.Join(", ", BuiltInServiceAccounts.All.Select(a => a.ClientId))}.";

                continue;
            }

            // A delegation-only account authenticates with client_credentials perfectly well and the
            // resulting token carries no authority at all, so a module holding one would fail on every call
            // it made with a refusal that looks like a missing role. It cannot be what anyone meant here:
            // this host acts as the platform, and there is no signed-in person for it to act on behalf of.
            if (account.RequiresDelegation)
            {
                yield return $"{SectionName}:Keys:{clientId} is a delegation-only account. It may act "
                             + "only on a person's behalf, and this worker acts as the platform — a token it "
                             + "obtained alone would carry no authority and every call would be refused.";
            }
        }

        // A key that does not parse would fail at the first token request, inside a Temporal activity, as a
        // cryptographic exception nobody connects to configuration.
        foreach (var (clientId, pem) in Keys)
        {
            if (string.IsNullOrWhiteSpace(pem))
                continue;

            string? problem = null;

            try
            {
                SigningKey.FromPem(pem);
            }
            catch (System.Security.Cryptography.CryptographicException error)
            {
                problem = error.Message;
            }

            if (problem is not null)
                yield return $"{SectionName}:Keys:{clientId} is not a private key an assertion can be signed with: {problem}";
        }
    }
}
