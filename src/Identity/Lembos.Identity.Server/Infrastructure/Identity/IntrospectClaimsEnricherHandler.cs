using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// OpenIddict server event handler that enriches introspection responses with permission and admin claims.
/// </summary>
internal sealed class IntrospectClaimsEnricherHandler(
    UserManager<ApplicationUser> userManager,
    PrincipalAuthority authority,
    ILogger<IntrospectClaimsEnricherHandler> logger)
    : IOpenIddictServerHandler<OpenIddictServerEvents.HandleIntrospectionRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; }
        = OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.HandleIntrospectionRequestContext>()
            .UseScopedHandler<IntrospectClaimsEnricherHandler>()
            // After AttachApplicationClaims, not after AttachPrincipal.
            //
            // The introspection pipeline runs AttachPrincipal, then AttachMetadataClaims, then
            // AttachApplicationClaims — and the last of those is what *populates* context.Claims from the
            // token principal. Ordered immediately after AttachPrincipal, as this was, every write here landed
            // in a dictionary that AttachApplicationClaims then filled in from the principal, so nothing this
            // handler did survived to the response. It ran on every request and had no effect: what a caller
            // saw was the claim set baked into the token at issue time.
            //
            // Worth stating plainly, because of what the ordering silently disabled. The narrowing below is
            // the step the comment in HandleAsync calls the one "without which delegation silently fails
            // open", and the status check is what makes archiving an account take effect before its token
            // expires. Neither was reaching the response.
            .SetOrder(OpenIddictServerHandlers.Introspection.AttachApplicationClaims.Descriptor.Order + 1_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleIntrospectionRequestContext context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));

        if (context.IsRejected)
            return;

        // Extract the subject from the claims dictionary or the validated token principal.
        var subject = context.Subject;
        if (string.IsNullOrEmpty(subject))
        {
            if (context.Claims.TryGetValue(OpenIddictConstants.Claims.Subject, out var subParam))
            {
                subject = subParam.GetRawValue()?.ToString();
            }

            if (string.IsNullOrEmpty(subject))
            {
                subject = context.GenericTokenPrincipal?
                    .FindFirst(OpenIddictConstants.Claims.Subject)?.Value;
            }
        }

        if (string.IsNullOrEmpty(subject) || !Guid.TryParse(subject, out _))
        {
            logger.LogDebug("[IntrospectEnricher] No valid subject found — returning early. " +
                            "Subject={Subject}, HasPrincipal={HasPrincipal}, ClaimsKeys=[{Keys}]",
                subject,
                context.GenericTokenPrincipal is not null,
                string.Join(", ", context.Claims.Keys));
            return;
        }

        logger.LogDebug("[IntrospectEnricher] Subject = {Subject}", subject);

        var user = await userManager.FindByIdAsync(subject);
        if (user is null)
        {
            logger.LogWarning("[IntrospectEnricher] User not found for subject {Subject} — returning early.", subject);
            return;
        }

        // ── Deprovisioning ──
        // The other half of the archived-account guard, and the half that decides what an *already issued*
        // token is worth. The sign-in manager refuses to mint anything new for a disabled account, but a
        // token minted minutes before it was archived stays syntactically valid until it expires — and the
        // Orchestrator asks this endpoint, not the token, what that principal may do. Reporting the roles
        // the account still nominally holds would keep a leaver fully authorized for the life of the token.
        //
        // Cleared rather than skipped, for the same reason the actor branch below clears: returning early
        // leaves whatever the token endpoint originally wrote in place, which is precisely the authority
        // being withdrawn.
        if (user.Status is not UserStatus.Active)
        {
            logger.LogWarning(
                "[IntrospectEnricher] Subject {Subject} is {Status}, not active — reporting the token as "
                + "carrying no permissions.", subject, user.Status);

            context.Claims.Remove(LembosClaims.Permission);
            context.Claims.Remove(LembosClaims.Admin);
            return;
        }

        // Add permission and admin claims from user roles
        var (permissions, isAdmin) = await ResolveAuthorityAsync(user);

        // ── Delegation ──
        // This is the step without which delegation silently fails open. The Orchestrator validates tokens by
        // introspection, so the permission set it acts on is whatever is written here — not what the token
        // endpoint put in the token. Re-deriving from the subject alone would hand back the user's *full*
        // authority for a token that was deliberately issued with less, and nothing would look wrong.
        var actorSubject = ResolveActorSubject(context);

        if (actorSubject is not null && Guid.TryParse(actorSubject, out _))
        {
            var actor = await userManager.FindByIdAsync(actorSubject);

            if (actor?.Type is not AccountType.Service || actor.Status is not UserStatus.Active)
            {
                // The actor was valid when the token was issued and is not now. Fail closed by reporting no
                // authority at all: falling through to the subject's own permissions would quietly *promote*
                // a delegated token the moment its actor was archived, which is the opposite of revocation.
                logger.LogWarning(
                    "[IntrospectEnricher] Actor {Actor} is missing, not a service account, or inactive — "
                    + "reporting the delegated token as carrying no permissions.", actorSubject);

                context.Claims.Remove(LembosClaims.Permission);
                context.Claims.Remove(LembosClaims.Admin);
                return;
            }

            var (actorPermissions, actorIsAdmin) = await ResolveAuthorityAsync(actor);

            permissions.IntersectWith(actorPermissions);
            isAdmin = isAdmin && actorIsAdmin;

            logger.LogDebug("[IntrospectEnricher] Delegated by {Actor}; narrowed to {Count} permissions.",
                actorSubject, permissions.Count);
        }

        if (permissions.Count > 0)
        {
            context.Claims[LembosClaims.Permission] = new OpenIddictParameter([.. permissions.Order()]);
        }
        else
        {
            // Explicitly cleared. An intersection can be empty, and leaving a previously-set value in place
            // would report more authority than the token carries.
            context.Claims.Remove(LembosClaims.Permission);
        }

        if (isAdmin)
        {
            context.Claims[LembosClaims.Admin] = new OpenIddictParameter(LembosClaims.AdminValue);
        }
        else
        {
            context.Claims.Remove(LembosClaims.Admin);
        }

        logger.LogDebug(
            "[IntrospectEnricher] Enrichment complete. permissions={PermCount}, admin={IsAdmin}",
            permissions.Count, isAdmin);
    }

    private Task<(HashSet<string> Permissions, bool IsAdmin)> ResolveAuthorityAsync(ApplicationUser user) =>
        authority.ResolveAsync(user);

    /// <summary>The <c>sub</c> of the <c>act</c> claim, when the token was issued through delegation.</summary>
    /// <remarks>
    /// Read from the claims dictionary first and the validated principal second, mirroring how the subject
    /// itself is resolved above — which of the two carries it depends on how the token reached this handler.
    /// </remarks>
    private static string? ResolveActorSubject(OpenIddictServerEvents.HandleIntrospectionRequestContext context)
    {
        if (context.Claims.TryGetValue(LembosClaims.Actor, out var parameter))
        {
            var subject = parameter[OpenIddictConstants.Claims.Subject]?.GetRawValue()?.ToString();
            if (!string.IsNullOrEmpty(subject))
                return subject;
        }

        var claim = context.GenericTokenPrincipal?.FindFirst(LembosClaims.Actor)?.Value;
        if (string.IsNullOrEmpty(claim))
            return null;

        try
        {
            return System.Text.Json.JsonDocument.Parse(claim)
                .RootElement
                .TryGetProperty(OpenIddictConstants.Claims.Subject, out var element)
                ? element.GetString()
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            // A malformed act claim is treated as absent rather than thrown: RFC 8693 requires act to be a
            // JSON object, so anything else is a token this server did not issue.
            return null;
        }
    }
}
