using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components.Authorization;
using StrawberryShake;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The signed-in reader's groups. They define what "mine" means everywhere the Portal offers it.
/// </summary>
/// <remarks>
/// Ownership is by group, so a thing that the reader's team owns is theirs, whoever created it. There is one
/// definition, used by the home page and by every list's "Mine" filter, so the two cannot disagree about what is yours.
/// </remarks>
public static class MyGroups
{
    /// <summary>The reader's principal id, from the token's subject.</summary>
    public static async Task<Guid?> UserIdAsync(AuthenticationStateProvider auth)
    {
        var state = await auth.GetAuthenticationStateAsync();
        var subject = state.User.FindFirst("sub")?.Value
                      ?? state.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

        return Guid.TryParse(subject, out var id) ? id : null;
    }

    /// <summary>
    /// The ids of the groups the reader belongs to. The list is empty, not null, when they belong to none or cannot be
    /// identified. So a "mine" filter built from it matches nothing rather than everything.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> IdsAsync(
        AuthenticationStateProvider auth,
        IOrchestratorClient orchestrator,
        CancellationToken cancellationToken)
    {
        if (await UserIdAsync(auth) is not { } userId)
            return [];

        var result = await orchestrator.SearchGroups.ExecuteAsync(null, userId, 50, cancellationToken);

        return result.IsErrorResult()
            ? []
            : [.. (result.Data?.GroupsConnection?.Nodes ?? []).Select(group => group.Id)];
    }
}
