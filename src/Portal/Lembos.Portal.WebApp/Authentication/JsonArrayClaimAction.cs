using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OAuth.Claims;

namespace Lembos.Portal.WebApp.Authentication;

/// <summary>
/// Maps a userinfo value that may be an array into one claim per element.
/// </summary>
/// <remarks>
/// <c>MapJsonKey</c> takes a single value, and <c>MapAll</c> turns an array into one claim whose value is the text
/// <c>["Administrator"]</c>. <c>MapAllExcept</c> does not help: its <c>DeleteClaim</c> also removes the correct
/// <c>role</c> claims that came from the identity token.
/// </remarks>
internal sealed class JsonArrayClaimAction(string claimType, string jsonKey)
    : ClaimAction(claimType, ClaimValueTypes.String)
{
    public override void Run(JsonElement userData, ClaimsIdentity identity, string issuer)
    {
        if (!userData.TryGetProperty(jsonKey, out var value))
            return;

        switch (value.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var element in value.EnumerateArray())
                {
                    if (element.GetString() is { Length: > 0 } item)
                        identity.AddClaim(new Claim(ClaimType, item, ValueType, issuer));
                }

                break;

            case JsonValueKind.String when value.GetString() is { Length: > 0 } single:
                identity.AddClaim(new Claim(ClaimType, single, ValueType, issuer));
                break;
        }
    }
}
