using Lembos.Components.Icons;
using Lembos.Identity.Server.Configuration;

namespace Lembos.Identity.Server.Components.Shared;

/// <summary>Whose mark an external sign-in provider wears.</summary>
/// <remarks>
/// By type rather than by name, because the name is the operator's: an Entra entry called Corporate SSO is still
/// Microsoft's sign-in, and a generic one is only an issuer, which says nothing about whose logo it should wear. Null
/// for a provider with none — Keycloak, a generic issuer — which keeps the generic icon.
/// </remarks>
internal static class ExternalProviderBrand
{
    public static Brand? Of(IdentityServerConfig configuration, string? provider) =>
        configuration.Identity.ExternalProviders.GetValueOrDefault(provider ?? "")?.Type switch
        {
            ExternalProviderType.GitHub => LembosBrands.GitHub,
            ExternalProviderType.GitLab => LembosBrands.GitLab,
            ExternalProviderType.Entra => LembosBrands.Microsoft,
            ExternalProviderType.Okta => LembosBrands.Okta,
            ExternalProviderType.Auth0 => LembosBrands.Auth0,
            ExternalProviderType.Google => LembosBrands.Google,
            _ => null
        };
}
