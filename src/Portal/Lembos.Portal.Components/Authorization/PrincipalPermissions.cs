using System.Security.Claims;
using Lembos.Core.Authorization;

namespace Lembos.Portal.Components.Authorization;

/// <summary>
/// What the signed-in principal may do, read from the token's claims.
/// </summary>
/// <remarks>
/// The Portal holds no authority of its own. A token arrives with one flat <c>permission</c> claim per permission
/// (ADR006), and that set is the whole answer to what to offer. The claims are read here rather than in each component,
/// so the claim type has one reader. This also means a page cannot consult <c>role</c> by mistake, which would look the
/// same until somebody re-scoped a role.
/// <para>
/// This class is in the Portal rather than in <c>Lembos.Components</c>, which Identity renders too. Identity
/// <em>issues</em> these claims and never reads them to decide what to draw. Shared chrome that could read them would
/// carry the Portal's authorization model into an application that has no use for it. It would also invite a sign-in
/// page to gate itself on a permission the person cannot hold until after they sign in.
/// </para>
/// </remarks>
public static class PrincipalPermissions
{
    extension(ClaimsPrincipal principal)
    {
        /// <summary>Whether the principal carries a matching permission claim.</summary>
        public bool HasPermission(string permission) =>
            !string.IsNullOrWhiteSpace(permission)
            && principal.HasClaim(LembosClaims.Permission, permission);

        /// <summary>Whether the principal holds every one of them. For a screen that needs a pair.</summary>
        public bool HasAllPermissions(params string[] permissions) =>
            permissions.All(principal.HasPermission);

        /// <summary>Whether the principal holds at least one. For a section reachable several ways.</summary>
        public bool HasAnyPermission(params string[] permissions) =>
            permissions.Any(principal.HasPermission);

        /// <summary>
        /// Who the principal is, as the Orchestrator records them. It is the token's subject, which Identity issues as
        /// the principal's id. Null for a principal that carries no subject. No page should treat such a principal as
        /// anybody.
        /// </summary>
        /// <remarks>
        /// Read under both names because the OpenID Connect handler maps <c>sub</c> to the name-identifier claim
        /// type unless told not to, and which one a principal carries depends on how it signed in.
        /// </remarks>
        public Guid? PrincipalId =>
            Guid.TryParse(
                principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value,
                out var id)
                ? id
                : null;
    }
}
