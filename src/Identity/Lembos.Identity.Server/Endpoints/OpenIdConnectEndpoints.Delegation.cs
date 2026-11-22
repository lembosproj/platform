using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Endpoints;

public static partial class OpenIdConnectEndpoints
{
    /// <summary>Writes who may act for this person onto a token being issued to them.</summary>
    /// <remarks>
    /// One grant gives two things, because two parties check them:
    /// <list type="number">
    /// <item><description><c>may_act</c>, RFC 8693's claim for "this token may be exchanged by that party", which the
    /// token exchange enforces.</description></item>
    /// <item><description>The authorised client as an extra <b>audience</b>. OpenIddict refuses a subject token whose
    /// audiences and presenters do not name the requesting client (<c>ID2187</c>) before the exchange endpoint is
    /// reached.</description></item>
    /// </list>
    /// Audiences are only added to, never introduced: adding the first audience would narrow a token that other
    /// resource servers already use.
    /// </remarks>
    private static async Task ApplyDelegationGrantsAsync(
        ClaimsIdentity identity,
        ApplicationUser user,
        UserManager<ApplicationUser> userManager,
        DelegationGrants delegationGrants)
    {
        var subject = await userManager.GetUserIdAsync(user);
        var clients = await delegationGrants.ForSubjectAsync(subject);

        if (clients.Count == 0)
            return;

        identity.SetClaim(LembosClaims.MayAct, MayActFor(clients));

        var audiences = identity.GetResources();

        if (audiences.Length > 0)
            identity.SetResources([.. audiences.Union(clients, StringComparer.Ordinal)]);
    }

    /// <summary>The <c>may_act</c> value for a set of authorised clients.</summary>
    /// <remarks>
    /// One object for one agent, the shape RFC 8693 specifies. An array for several, which the RFC has no shape for,
    /// but dropping a grant the person gave would be worse. <see cref="SubjectTokenPermits"/> reads both forms.
    /// </remarks>
    private static JsonNode MayActFor(IReadOnlyList<string> clientIds) =>
        clientIds.Count == 1
            ? Actor(clientIds[0])
            : new JsonArray([.. clientIds.Select(clientId => (JsonNode)Actor(clientId))]);

    private static JsonObject Actor(string clientId) => new()
    {
        [OpenIddictConstants.Claims.ClientId] = clientId,
        [PrincipalTypeClaimName] = PrincipalTypeService
    };

    /// <summary>Whether the subject token authorises <paramref name="clientId"/> to act for its subject.</summary>
    /// <remarks>
    /// Absent means no. A token issued before any grant carries no <c>may_act</c>, and nobody consented for it.
    /// </remarks>
    private static bool SubjectTokenPermits(ClaimsPrincipal? subjectToken, string clientId)
    {
        if (subjectToken?.GetClaim(LembosClaims.MayAct) is not { Length: > 0 } value)
            return false;

        try
        {
            var permitted = JsonNode.Parse(value);

            return permitted switch
            {
                JsonArray actors => actors.Any(actor => Names(actor, clientId)),
                JsonObject actor => Names(actor, clientId),
                _ => false
            };
        }
        catch (JsonException)
        {
            // Not a token this issuer minted, or one whose claim was rewritten. Either way it grants nothing.
            return false;
        }

        static bool Names(JsonNode? actor, string clientId) =>
            actor?[OpenIddictConstants.Claims.ClientId]?.GetValue<string>() == clientId;
    }
}
