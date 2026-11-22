using Lembos.Orchestrator.Application.Abstractions;

namespace Lembos.Orchestrator.Application.Authorization;

/// <summary>
/// Resolves the reach behind the current request once, including the actor's when the request is delegated.
/// </summary>
/// <remarks>
/// Registered as scoped, so the instance is the cache. An unauthenticated request resolves without a query. There is
/// no principal to look up, and a query would make every anonymous request pay for the answer "nothing".
/// <para>
/// The actor's reach is resolved here, not asserted by the token, and it must be. Identity computes the delegated
/// <em>permission</em> set when it issues the token, because permissions are its own data. But Identity holds no group
/// memberships and no scope grants, so only this service can answer the reach half of that intersection.
/// </para>
/// </remarks>
public sealed class CurrentPrincipalReach(ICurrentPrincipal principal, IPrincipalReachStore store)
    : ICurrentPrincipalReach
{
    private RequestReach? _resolved;

    public async ValueTask<RequestReach> ResolveAsync(CancellationToken cancellationToken = default)
    {
        if (_resolved is { } cached)
            return cached;

        if (principal.PrincipalId is not { } principalId)
            return _resolved = new RequestReach(PrincipalReach.None, null);

        var subject = await store.GetAsync(principalId, cancellationToken);

        // Only a genuinely different actor narrows anything. A token whose act claim names the subject itself
        // is a machine acting for itself, which is not delegation and must not be asked to reach twice.
        if (principal.ActorId is not { } actorId || actorId == principalId)
            return _resolved = new RequestReach(subject, null);

        return _resolved = new RequestReach(subject, await store.GetAsync(actorId, cancellationToken));
    }
}
