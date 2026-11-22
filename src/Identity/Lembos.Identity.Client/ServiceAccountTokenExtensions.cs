using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lembos.Identity.Client;

/// <summary>
/// Makes a service account's token available, and points a client at it.
/// </summary>
/// <remarks>
/// Two calls, kept separate on purpose. <c>AddServiceAccountToken</c> makes an identity available.
/// <c>WithServiceAccountToken</c> decides which identity a given client presents. Keeping them apart lets one
/// module hold an account that another module's clients cannot use by accident, because every registration that
/// uses the account names it.
/// </remarks>
public static class ServiceAccountTokenExtensions
{
    /// <summary>The named client that a source uses to reach the token endpoint; one per account.</summary>
    /// <remarks>
    /// A client of its own, without the token handler attached, because getting a token must not require a token.
    /// </remarks>
    public static string ClientNameFor(string clientId) => $"token:{clientId}";

    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers one service account's token source and handler, keyed by its client id.
        /// </summary>
        /// <param name="issuer">The Identity Server's address as it serves it.</param>
        /// <param name="scopes">
        /// Asked for with every token; <see cref="TokenGrant.PlatformScope"/> carries the APIs.
        /// </param>
        public IServiceCollection AddServiceAccountToken(
            string clientId,
            SigningKey key,
            Uri issuer,
            IReadOnlyList<string> scopes)
        {
            var name = ClientNameFor(clientId);
            services.AddHttpClient(name);

            services.AddKeyedSingleton(clientId, (provider, _) =>
            {
                var clients = provider.GetRequiredService<IHttpClientFactory>();
                var clock = provider.GetService<TimeProvider>();

                return new ServiceAccountTokenSource(
                    ClientCredential.Key(clientId, key),
                    scopes,
                    () => new TokenClient(clients.CreateClient(name), issuer, clock),
                    provider.GetRequiredService<ILogger<ServiceAccountTokenSource>>(),
                    clock);
            });

            // Transient, as every DelegatingHandler must be: the factory owns the lifetime of a handler chain and
            // disposes it on rotation, so a shared instance would be disposed out from under the clients holding it.
            services.AddKeyedTransient(clientId, (provider, account) =>
                new ServiceAccountTokenHandler(provider.GetRequiredKeyedService<ServiceAccountTokenSource>(account)));

            return services;
        }
    }

    extension(IHttpClientBuilder client)
    {
        /// <summary>Makes this client carry the token of one service account.</summary>
        /// <remarks>
        /// The account must have been registered with <c>AddServiceAccountToken</c>. A client pointed at an account
        /// that the host does not hold fails when it is first used, not at startup.
        /// </remarks>
        public IHttpClientBuilder WithServiceAccountToken(string clientId) =>
            client.AddHttpMessageHandler(provider =>
                provider.GetRequiredKeyedService<ServiceAccountTokenHandler>(clientId));
    }
}
