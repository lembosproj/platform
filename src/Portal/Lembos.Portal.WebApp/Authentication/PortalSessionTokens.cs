using Lembos.Core.Authorization;
using Lembos.Portal.Components.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>A session's tokens as the store holds them, with the permissions each carries.</summary>
/// <remarks>
/// The token is read, not validated, for the reason <see cref="PermissionClaimsTransformation"/> gives.
/// </remarks>
internal sealed class PortalSessionTokens(PortalTokenStore store, PortalAccessTokenProvider provider) : ISessionTokens
{
    private static readonly JsonWebTokenHandler Handler = new();

    public async Task<SessionToken?> CurrentAsync(string sessionId, CancellationToken cancellationToken) =>
        Read(await store.GetAsync(sessionId, cancellationToken));

    public async Task<SessionToken?> RenewAsync(string sessionId, SessionToken replacing, CancellationToken cancellationToken) =>
        Read(await provider.RenewAsync(sessionId, replacing.AccessToken, cancellationToken));

    private static SessionToken? Read(TokenSet? tokens) =>
        tokens is null ? null : new SessionToken(tokens.AccessToken, PermissionsOf(tokens.AccessToken));

    /// <summary>The <c>permission</c> claims an access token carries; none for one this cannot read.</summary>
    internal static IReadOnlySet<string> PermissionsOf(string accessToken)
    {
        if (!Handler.CanReadToken(accessToken))
            return new HashSet<string>(StringComparer.Ordinal);

        return Handler.ReadJsonWebToken(accessToken).Claims
            .Where(claim => claim.Type == LembosClaims.Permission)
            .Select(claim => claim.Value)
            .ToHashSet(StringComparer.Ordinal);
    }
}
