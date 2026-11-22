using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Orchestrator.GraphQL.Client;

/// <summary>Registers the generated client against a given Orchestrator.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Adds the Orchestrator's GraphQL client, handing the caller its HTTP pipeline to configure.
    /// </summary>
    /// <param name="baseAddress">
    /// The Orchestrator's origin, which is a service-discovery name under Aspire. The <c>/graphql</c> path is
    /// appended here so that no caller has to know it.
    /// </param>
    /// <param name="configureHttpClient">
    /// The handler chain: authentication, resilience, service discovery. Each consumer authenticates in its own way.
    /// The Portal forwards the signed-in user's token, and the CI tool sends the token of the pipeline's service
    /// account. Neither should have to know how the client is built to do that.
    /// </param>
    public static IServiceCollection AddOrchestratorGraphQLClient(
        this IServiceCollection services,
        string baseAddress,
        Action<IHttpClientBuilder>? configureHttpClient = null)
    {
        services
            .AddOrchestratorClient()
            .ConfigureHttpClient(
                client => client.BaseAddress = new Uri($"{baseAddress.TrimEnd('/')}/graphql"),
                builder => configureHttpClient?.Invoke(builder));

        return services;
    }

    /// <summary>
    /// Adds the client for the internal schema, which the Orchestrator serves only to the platform's own machines
    /// (ADR009).
    /// </summary>
    /// <param name="baseAddress">
    /// The Orchestrator's internal listener, the only one that the internal schema answers on. Its path is appended
    /// here.
    /// </param>
    /// <param name="configureHttpClient">The handler chain, as for the public client.</param>
    internal static IServiceCollection AddOrchestratorInternalGraphQLClient(
        this IServiceCollection services,
        string baseAddress,
        Action<IHttpClientBuilder>? configureHttpClient = null)
    {
        services
            .AddOrchestratorInternalClient()
            .ConfigureHttpClient(
                client => client.BaseAddress = new Uri($"{baseAddress.TrimEnd('/')}/internal/graphql"),
                builder => configureHttpClient?.Invoke(builder));

        return services;
    }
}
