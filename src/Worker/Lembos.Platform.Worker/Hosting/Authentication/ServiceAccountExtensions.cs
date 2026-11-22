using Lembos.Core.Authorization;
using Lembos.Identity.Client;
using Lembos.Platform.Worker.Configuration;

namespace Lembos.Platform.Worker.Hosting.Authentication;

/// <summary>
/// Registers the identities this host authenticates as, and points a client at one of them.
/// </summary>
/// <remarks>
/// The same two calls as <see cref="ServiceAccountTokenExtensions"/>, but they take a
/// <see cref="BuiltInServiceAccount"/> and read its key from this host's configuration, so a worker names the account
/// it runs as and never handles a key.
/// </remarks>
internal static class ServiceAccountExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers one service account: its token source and its handler, keyed by client id.
        /// </summary>
        public IServiceCollection AddServiceAccount(
            BuiltInServiceAccount account,
            ServiceAccountsConfig identity)
        {
            var key = SigningKey.FromPem(identity.PrivateKeyFor(account)
                ?? throw new InvalidOperationException(
                    $"No private key was supplied for the '{account.ClientId}' service account at "
                    + $"{ServiceAccountsConfig.SectionName}:Keys:{account.ClientId}."));

            return services.AddServiceAccountToken(account.ClientId, key, new Uri(identity.Url), identity.Scopes);
        }
    }

    extension(IHttpClientBuilder client)
    {
        /// <summary>
        /// Makes this client authenticate as one named service account.
        /// </summary>
        /// <remarks>
        /// The account must be registered with <c>AddServiceAccount</c> first. A client pointed at an account this host
        /// does not hold fails when it is first used, not at startup.
        /// </remarks>
        public IHttpClientBuilder WithServiceAccount(BuiltInServiceAccount account) =>
            client.WithServiceAccountToken(account.ClientId);
    }
}
