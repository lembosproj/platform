using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Portal.Components.Authorization;
using StrawberryShake;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>A person's access as the Orchestrator holds it, read as the Portal's watcher.</summary>
/// <remarks>
/// The watcher, not the person: a person whose roles were all taken away cannot read their own access, and that is when
/// the Portal has to learn of it (ADR013). It reads on the internal listener, as the watcher's streams do (ADR009).
/// </remarks>
internal sealed class PersonAccessReader(IOrchestratorInternalClient orchestrator) : IPersonAccessReader
{
    public async Task<PersonAccess?> ReadAsync(Guid personId, CancellationToken cancellationToken)
    {
        var result = await orchestrator.GetPersonAccess.ExecuteAsync(personId, cancellationToken);

        result.EnsureNoErrors();

        if (result.Data?.User is not { } user)
            return null;

        return new PersonAccess(
            user.EffectivePermissions.ToHashSet(StringComparer.Ordinal),
            user.AwaitsIdentitySync || user.Roles.Any(role => role.AwaitsIdentitySync),
            [.. user.Roles.Select(role => role.Id)]);
    }
}
