using System.Security.Claims;
using System.Text.Json.Nodes;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

public static partial class OpenIdConnectEndpoints
{
    /// <summary>
    /// A hash of a password nobody knows, verified against when the name is unknown so both refusals take
    /// the same time. Computed once: hashing is deliberately slow, and that is the cost being matched.
    /// </summary>
    private static readonly string UnknownUserPasswordHash =
        new PasswordHasher<ApplicationUser>().HashPassword(NobodyInParticular, Guid.NewGuid().ToString("N"));

    /// <summary>The account the hash above is verified against. The hasher reads nothing from it.</summary>
    private static ApplicationUser NobodyInParticular => new() { DisplayName = "nobody" };

    private static async Task<IResult> ExchangeTokenAsync(HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] PrincipalAuthority authority,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromServices] IOpenIddictAuthorizationManager authorizationManager,
        [FromServices] IOpenIddictScopeManager scopeManager,
        [FromServices] DelegationGrants delegationGrants,
        [FromServices] IPasswordHasher<ApplicationUser> passwordHasher)
    {
        var request = context.GetOpenIddictServerRequest() ??
                      throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        if (request.IsClientCredentialsGrantType())
        {
            // OpenIddict has already authenticated the client by the time this runs, so the client id here is
            // proven, not claimed. What is still unknown is which principal it acts as.
            var account = await userManager.Users
                .SingleOrDefaultAsync(user => user.ClientId == request.ClientId);

            if (account?.Type is not AccountType.Service)
            {
                // One message for "no account linked" and for "linked to a person", because the difference is
                // not the caller's business and telling them narrows a search for a client worth attacking.
                return Refuse(OpenIddictConstants.Errors.UnauthorizedClient,
                    "This client is not registered to act as a service account.");
            }

            if (account.Status is not UserStatus.Active)
            {
                return Refuse(OpenIddictConstants.Errors.InvalidGrant,
                    "The service account is not active.");
            }

            if (account.RequiresDelegation)
            {
                // The whole meaning of RequiresDelegation is this refusal. Without it the flag is a comment,
                // and an AI agent's account would quietly hold standalone authority.
                return Refuse(OpenIddictConstants.Errors.InvalidGrant,
                    "This service account may only act on behalf of a user, through token exchange.");
            }

            var machine = new ClaimsIdentity(
                authenticationType: TokenValidationParameters.DefaultAuthenticationType,
                nameType: OpenIddictConstants.Claims.Name,
                roleType: OpenIddictConstants.Claims.Role);

            // Deliberately NOT gated on signInManager.CanSignInAsync. That check exists to refuse a service
            // account every interactive path, and this is the one path it is supposed to have — asking it
            // here would refuse every machine token. Do not "fix" this by adding the call.
            //
            // No email claim: a service account has no address. No membership claim either — a machine's
            // reach comes from an explicit grant, never from belonging to a group.
            machine.SetClaim(FrameworkScopeName, FrameworkScopeValue)
                .SetClaim(OpenIddictConstants.Claims.Subject, await userManager.GetUserIdAsync(account))
                .SetClaim(OpenIddictConstants.Claims.Name, account.DisplayName)
                .SetClaim(OpenIddictConstants.Claims.PreferredUsername, await userManager.GetUserNameAsync(account))
                // Which credential was used, so an audit can tell two clients sharing one account apart.
                .SetClaim(OpenIddictConstants.Claims.ClientId, request.ClientId)
                .SetClaim(PrincipalTypeClaimName, PrincipalTypeService)
                .SetClaims(OpenIddictConstants.Claims.Role, [.. await userManager.GetRolesAsync(account)]);

            var (machinePermissions, machineIsAdmin) =
                await GetPermissionClaimValuesAsync(authority, account);

            if (machinePermissions.Count > 0)
                machine.SetClaims(LembosClaims.Permission, [.. machinePermissions]);
            if (machineIsAdmin)
                machine.SetClaim(LembosClaims.Admin, LembosClaims.AdminValue);

            // offline_access is dropped because a client_credentials grant must not yield a refresh token
            // (RFC 6749 §4.4.3) — the client can simply ask again, and it always can. openid is dropped
            // because there is no end user to describe and so no id_token to issue.
            machine.SetScopes(request.GetScopes()
                .Except([OpenIddictConstants.Scopes.OfflineAccess, OpenIddictConstants.Scopes.OpenId]));
            machine.SetResources(await scopeManager.ListResourcesAsync(machine.GetScopes()).ToListAsync());
            machine.SetDestinations(claim => claim.GetDestItems());

            return Results.SignIn(new ClaimsPrincipal(machine),
                authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        if (request.IsPasswordGrantType())
        {
            var user = await userManager.FindByNameAsync(request.Username!);
            if (user is null)
            {
                // A name that exists costs a hash verification before it is refused; one that does not used to
                // be refused at once, and the difference was measurable — the endpoint answered "is this an
                // account" faster than it answered "is this the password". The same verification, against a
                // hash no password matches, closes the gap.
                passwordHasher.VerifyHashedPassword(NobodyInParticular, UnknownUserPasswordHash, request.Password!);

                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "The username or password is invalid."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            var result = await signInManager.CheckPasswordSignInAsync(user, request.Password!, lockoutOnFailure: true);
            if (!result.Succeeded)
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "The username or password is invalid."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            // A grant carries a password and nothing else, so it would be the way round a second factor for
            // every account that has one — and for an administrator who must have one. Asked after the
            // password, so the answer tells nobody who did not already know it whether an account has one.
            // The sign-in manager's answer includes the administrator rule (ServiceAccountSignInManager).
            if (await signInManager.IsTwoFactorEnabledAsync(user))
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "This account signs in with a second factor, which the password grant cannot carry. "
                            + "Sign in through the browser instead."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            // The activation and the record that the Orchestrator owes one commit together; see
            // AccountActivation for why that is not a fire-and-forget call here.
            if (user.Status == UserStatus.Invited)
            {
                var triggers = context.RequestServices.GetRequiredService<IWorkflowTriggerWriter>();
                await AccountActivation.ActivateAsync(userManager, triggers, user);
            }
            else if (user.Status != UserStatus.Active)
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "Your account is not active. Please contact an administrator."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            var identity = new ClaimsIdentity(
                authenticationType: TokenValidationParameters.DefaultAuthenticationType,
                nameType: OpenIddictConstants.Claims.Name,
                roleType: OpenIddictConstants.Claims.Role);

            identity.SetClaim(FrameworkScopeName, FrameworkScopeValue)
                .SetClaim(OpenIddictConstants.Claims.Subject, await userManager.GetUserIdAsync(user))
                .SetClaim(OpenIddictConstants.Claims.Email, await userManager.GetEmailAsync(user))
                .SetClaim(OpenIddictConstants.Claims.Name, user.DisplayName)
                .SetClaim(OpenIddictConstants.Claims.PreferredUsername, await userManager.GetUserNameAsync(user))
                .SetClaims(OpenIddictConstants.Claims.Role, [.. await userManager.GetRolesAsync(user)]);

            var (permissions, isAdmin) = await GetPermissionClaimValuesAsync(authority, user);
            if (permissions.Count > 0)
                identity.SetClaims(LembosClaims.Permission, [.. permissions]);
            if (isAdmin)
                identity.SetClaim(LembosClaims.Admin, LembosClaims.AdminValue);

            identity.SetScopes(request.GetScopes());
            identity.SetResources(await scopeManager.ListResourcesAsync(identity.GetScopes()).ToListAsync());
            await ApplyDelegationGrantsAsync(identity, user, userManager, delegationGrants);
            identity.SetDestinations(claim => claim.GetDestItems());

            return Results.SignIn(new ClaimsPrincipal(identity),
                authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        if (request.IsAuthorizationCodeGrantType() || request.IsDeviceCodeGrantType() ||
            request.IsRefreshTokenGrantType())
        {
            var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            var user = await userManager.FindByIdAsync(result.Principal!.GetClaim(OpenIddictConstants.Claims.Subject)!);
            if (user is null)
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "The token is no longer valid."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            if (!await signInManager.CanSignInAsync(user))
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "The user is no longer allowed to sign in."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            var identity = new ClaimsIdentity(result.Principal!.Claims,
                authenticationType: TokenValidationParameters.DefaultAuthenticationType,
                nameType: OpenIddictConstants.Claims.Name,
                roleType: OpenIddictConstants.Claims.Role);

            // Override the user claims present in the principal in case they
            // changed since the authorization code/refresh token was issued.
            identity.SetClaim(FrameworkScopeName, FrameworkScopeValue)
                .SetClaim(OpenIddictConstants.Claims.Subject, await userManager.GetUserIdAsync(user))
                .SetClaim(OpenIddictConstants.Claims.Email, await userManager.GetEmailAsync(user))
                .SetClaim(OpenIddictConstants.Claims.Name, user.DisplayName)
                .SetClaim(OpenIddictConstants.Claims.PreferredUsername, await userManager.GetUserNameAsync(user))
                .SetClaims(OpenIddictConstants.Claims.Role, [.. await userManager.GetRolesAsync(user)]);

            var (permissions, isAdmin) = await GetPermissionClaimValuesAsync(authority, user);
            if (permissions.Count > 0)
                identity.SetClaims(LembosClaims.Permission, [.. permissions]);
            if (isAdmin)
                identity.SetClaim(LembosClaims.Admin, LembosClaims.AdminValue);

            await ApplyDelegationGrantsAsync(identity, user, userManager, delegationGrants);
            identity.SetDestinations(claim => claim.GetDestItems());

            return Results.SignIn(new ClaimsPrincipal(identity),
                authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        if (request.IsTokenExchangeGrantType())
        {
            // May represent a client rather than a person: a client_credentials token can be presented as the
            // subject of an exchange, which is why the delegation checks below resolve it rather than trust it.
            var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

            var actor = result.Properties?.GetParameter<ClaimsPrincipal>(OpenIddictServerAspNetCoreConstants.Properties
                .ActorTokenPrincipal);

            var user = await userManager.FindByIdAsync(result.Principal!.GetClaim(OpenIddictConstants.Claims.Subject)!);
            if (user is null)
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "The token is no longer valid."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            if (!await signInManager.CanSignInAsync(user))
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] =
                            OpenIddictConstants.Errors.InvalidGrant,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                            "The user is no longer allowed to sign in."
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }


            var identity = new ClaimsIdentity(
                authenticationType: TokenValidationParameters.DefaultAuthenticationType,
                nameType: OpenIddictConstants.Claims.Name,
                roleType: OpenIddictConstants.Claims.Role);

            identity.SetClaim(FrameworkScopeName, FrameworkScopeValue)
                .SetClaim(OpenIddictConstants.Claims.Subject, await userManager.GetUserIdAsync(user))
                .SetClaim(OpenIddictConstants.Claims.Email, await userManager.GetEmailAsync(user))
                .SetClaim(OpenIddictConstants.Claims.Name, user.DisplayName)
                .SetClaim(OpenIddictConstants.Claims.PreferredUsername, await userManager.GetUserNameAsync(user))
                .SetClaims(OpenIddictConstants.Claims.Role, [.. await userManager.GetRolesAsync(user)]);

            var (permissions, isAdmin) = await GetPermissionClaimValuesAsync(authority, user);

            // ── Delegation ──
            // An exchange means "this machine is acting for this person". The authority that results is the
            // *intersection* of the two, never the union and never simply the user's: a compromised integration
            // acting for an administrator must not thereby become an administrator.
            //
            // The actor is the authenticated client, and falls back to it rather than requiring an actor token.
            // RFC 8693 makes actor_token optional — the party performing the exchange is the actor when it is
            // absent — and reading only the token meant an exchange sent without one was not treated as a
            // delegation at all: the agent was handed the person's *entire* permission set, which is the exact
            // failure the intersection exists to prevent and the one it looked like it was preventing.
            var actorSubject = actor?.GetClaim(OpenIddictConstants.Claims.Subject)
                ?? (request.ClientId is { Length: > 0 } client
                    ? (await userManager.Users
                        .SingleOrDefaultAsync(candidate => candidate.ClientId == client))?.Id.ToString()
                    : null);

            var isDelegated = !string.IsNullOrEmpty(actorSubject)
                && !string.Equals(
                    identity.GetClaim(OpenIddictConstants.Claims.Subject), actorSubject, StringComparison.Ordinal);

            if (isDelegated)
            {
                // The actor is resolved and checked, not merely echoed. Previously only its subject string
                // was copied into the act claim, so an actor token for a deleted or archived account — or for
                // a person rather than a machine — was accepted without question.
                var actorAccount = await userManager.FindByIdAsync(actorSubject!);

                if (actorAccount?.Type is not AccountType.Service)
                {
                    return Refuse(OpenIddictConstants.Errors.InvalidGrant,
                        "The actor token does not represent a service account.");
                }

                if (actorAccount.Status is not UserStatus.Active)
                {
                    return Refuse(OpenIddictConstants.Errors.InvalidGrant,
                        "The service account acting here is not active.");
                }

                // Deliberately no CanSignInAsync on the actor: a service account is refused by that check by
                // design, and asking it here would make delegation impossible for every machine.

                // ── The subject's half of RFC 8693 ──
                // Everything above establishes that the actor is a machine in good standing. None of it
                // establishes that the person agreed to be acted for, which is a different question with a
                // different answer per person — so it is asked of the subject token, where the answer was
                // written when the token was issued.
                //
                // Read from the token rather than looked up here on purpose: a grant withdrawn after this
                // token was minted should stop the *next* exchange, and re-reading the store would instead
                // make an already-issued token's meaning change under the person holding it. The audience
                // OpenIddict validates and this claim are written together, from one grant.
                //
                // Matched against the client that authenticated for this exchange rather than against the
                // actor account's own client id. They are the same string in every legitimate case, and this
                // one is the one OpenIddict proved: it is who is asking, not who the token says they are.
                if (request.ClientId is not { Length: > 0 } actingClient
                    || !SubjectTokenPermits(result.Principal, actingClient))
                {
                    return Refuse(OpenIddictConstants.Errors.InvalidGrant,
                        "The person named by the subject token has not authorised this application to act "
                        + "on their behalf.");
                }

                var (actorPermissions, actorIsAdmin) =
                    await GetPermissionClaimValuesAsync(authority, actorAccount);

                permissions = [.. permissions.Intersect(actorPermissions, StringComparer.Ordinal).Order()];
                isAdmin = isAdmin && actorIsAdmin;

                // Note: IdentityModel doesn't support serializing ClaimsIdentity.Actor to the
                // standard "act" claim yet, which requires adding the "act" claim manually.
                //
                // For more information, see
                // https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/pull/3219.
                //
                // The act claim says who acted, and with which credential. The narrowed permissions go in the
                // ordinary top-level claims, so a resource server reading "permission" gets an already-intersected
                // set without having to know delegation exists; the Orchestrator reads act for the other half,
                // reach, which only it can answer (ADR006).
                //
                // LembosClaims.Actor, not OpenIddict's Claims.Actor: that constant is "actor", which no reader of
                // RFC 8693 looks for. Written under it, the Orchestrator found nobody acting on any delegated call,
                // and a machine acting for a person reached everything the person did.
                identity.SetClaim(LembosClaims.Actor,
                    new JsonObject
                    {
                        [OpenIddictConstants.Claims.Subject] = actorSubject,
                        [PrincipalTypeClaimName] = PrincipalTypeService,
                        [OpenIddictConstants.Claims.ClientId] = actorAccount.ClientId
                    });
            }

            if (permissions.Count > 0)
                identity.SetClaims(LembosClaims.Permission, [.. permissions]);
            if (isAdmin)
                identity.SetClaim(LembosClaims.Admin, LembosClaims.AdminValue);

            identity.SetScopes(request.GetScopes());
            identity.SetResources(await scopeManager.ListResourcesAsync(identity.GetScopes()).ToListAsync());
            identity.SetDestinations(claim => claim.GetDestItems());

            return Results.SignIn(new ClaimsPrincipal(identity),
                authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        // A grant the server advertises but this method has no branch for lands here. It is returned as an
        // OAuth error rather than thrown, because a throw becomes a 500 that reads as an outage instead of a
        // refusal — which is precisely how `client_credentials` and `hybrid` stayed enabled-but-unimplemented
        // without anyone noticing. A caller can act on `unsupported_grant_type`; it cannot act on a 500.
        return Refuse(
            OpenIddictConstants.Errors.UnsupportedGrantType,
            "The specified grant type is not supported.");
    }
}
