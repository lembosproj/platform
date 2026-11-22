using Lembos.Identity.Client;

namespace Lembos.Platform.Worker.Hosting.Authentication;

/// <summary>
/// Authenticates as whichever service account the running activity belongs to.
/// </summary>
/// <remarks>
/// Only for the generated Orchestrator client, which several workers share as a single type with a single pipeline.
/// A client that one worker owns uses <c>WithServiceAccount</c>, which names the account at the registration. A call
/// outside any scope is refused: a default account would let a worker silently borrow another's identity, and an
/// unauthenticated call would fail as a 401 that looks like a wrong key.
/// </remarks>
internal static class ScopedServiceAccountHandler
{
    /// <summary>A token handler that picks the account as each call is sent, from the activity's scope.</summary>
    public static ServiceAccountTokenHandler Create(IServiceProvider services) =>
        new(() =>
        {
            var account = ServiceAccountScope.Account
                ?? throw new InvalidOperationException(
                    "An Orchestrator call was made outside any service-account scope, so there is no identity "
                    + "to present. Activities acquire one from their module's worker interceptor; a call from "
                    + "outside an activity has to enter a scope itself.");

            return services.GetRequiredKeyedService<ServiceAccountTokenSource>(account.ClientId);
        });
}
