using Lembos.Core.Authorization;
using Lembos.Identity.Server.Components.Pages.Account;
using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using OpenIddict.Client.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

internal static class IdentityEndpoints
{
    // These endpoints are required by the Identity Razor components defined in the /Components/Account/Pages directory of this project.
    public static IEndpointConventionBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // Rate limiting is applied globally by path (see SetupRateLimitingExtensions) rather than per group,
        // so that it also covers the statically rendered sign-in pages, which never reach this group.
        var accountGroup = endpoints.MapGroup("/account");

        // External login endpoint
        accountGroup.MapPost("/perform-external-login", PerformExternalLoginAsync);

        // A POST so a crafted image tag cannot sign somebody out, and checked for the token the form carries:
        // an endpoint that binds no form value is not given that check by the framework, so without this it
        // accepted the POST from any site — the verb alone was the whole protection.
        accountGroup.MapPost("/logout", LogoutAsync).WithMetadata(new RequireAntiforgeryTokenAttribute());

        // Passkey endpoints
        accountGroup.MapPost("/passkey-creation-options", PasskeyCreationOptionsAsync);

        accountGroup.MapPost("/passkey-request-options", PasskeyRequestOptionsAsync);

        // Endpoint to refresh server-side sign-in (used after profile changes that affect claims)
        accountGroup.MapGet("/refresh-signin", RefreshSignInAsync).RequireAuthorization();

        var manageGroup = accountGroup.MapGroup("/manage").RequireAuthorization();

        // A form post from the Passkeys sheet, answered with a redirect back to it. The token is checked inside
        // rather than by the framework's form binding, so a stale page is sent back with a reason instead of
        // being shown a bare 400.
        manageGroup.MapPost("/add-passkey", AddPasskeyAsync).DisableAntiforgery();

        // Link external login endpoint
        manageGroup.MapPost("/link-external-login", LinkExternalLoginAsync);
        manageGroup.MapGet("/link-external-login-callback", LinkExternalLoginCallbackAsync);

        return accountGroup;
    }

    private static Task<IResult> PerformExternalLoginAsync(
        HttpContext context,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromForm] string provider,
        [FromForm] string returnUrl)
    {
        IEnumerable<KeyValuePair<string, StringValues>> query =
        [
            new("returnUrl", returnUrl),
            new("action", ExternalLoginActions.LoginCallback)
        ];

        var redirectUrl = UriHelper.BuildRelative(
            context.Request.PathBase,
            "/account/external-login",
            QueryString.Create(query));

        var properties = signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
        properties.SetString(OpenIddictClientAspNetCoreConstants.Properties.ProviderName, provider);
        return Task.FromResult<IResult>(TypedResults.Challenge(properties,
            [OpenIddictClientAspNetCoreDefaults.AuthenticationScheme]));
    }

    private static async Task<IResult> LogoutAsync([FromServices] SignInManager<ApplicationUser> signInManager)
    {
        await signInManager.SignOutAsync();
        return TypedResults.Redirect("/account/login");
    }

    /// <summary>
    /// Validates the request's antiforgery token, returning a refusal rather than letting one escape.
    /// </summary>
    /// <remarks>
    /// <see cref="IAntiforgery.ValidateRequestAsync"/> throws on failure, and the failure is ordinary: a cookie sealed
    /// by a data-protection key this process no longer has, or a page left open across a sign-out or in a second tab.
    /// On the sign-in page a 500 reads as "the identity provider is down". A 400 is true, and tells the client to
    /// reload.
    /// </remarks>
    internal static async Task<IResult?> RefuseIfAntiforgeryFailsAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return null;
        }
        catch (AntiforgeryValidationException exception)
        {
            // Logged rather than swallowed: a burst of these is how a reset key ring announces itself, and
            // the message names which of the two failures it was.
            context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(IdentityEndpoints))
                .LogInformation(
                    exception,
                    "Antiforgery validation failed for {Path}; the caller's page or cookie is stale.",
                    context.Request.Path);

            return Results.Problem(
                title: "The antiforgery token is missing, stale, or does not match.",
                detail: "Reload the page and try again.",
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> PasskeyCreationOptionsAsync(
        HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromServices] IAntiforgery antiforgery)
    {
        if (await RefuseIfAntiforgeryFailsAsync(context, antiforgery) is { } refusal)
            return refusal;

        var user = await userManager.GetUserAsync(context.User);
        if (user is null)
        {
            return Results.NotFound($"Unable to load user with ID '{userManager.GetUserId(context.User)}'.");
        }

        var userId = await userManager.GetUserIdAsync(user);
        var userName = await userManager.GetUserNameAsync(user) ?? "User";
        var optionsJson = await signInManager.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = userId,
            Name = userName,
            DisplayName = userName
        });
        return TypedResults.Content(optionsJson, contentType: "application/json");
    }

    private static async Task<IResult> PasskeyRequestOptionsAsync(
        HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromServices] IAntiforgery antiforgery,
        [FromQuery] string? username)
    {
        if (await RefuseIfAntiforgeryFailsAsync(context, antiforgery) is { } refusal)
            return refusal;

        var user = string.IsNullOrEmpty(username) ? null : await userManager.FindByNameAsync(username);
        var optionsJson = await signInManager.MakePasskeyRequestOptionsAsync(user);
        return TypedResults.Content(optionsJson, contentType: "application/json");
    }

    internal const int MaxPasskeyCount = 20;

    /// <summary>
    /// Finishes adding a passkey: the browser's credential is checked against the ceremony this server started,
    /// stored under the name the person gave it, and the person is sent back to the Passkeys sheet.
    /// </summary>
    /// <remarks>
    /// A native form post rather than a call from the sheet's circuit: the framework keeps the ceremony's state in a
    /// cookie written by the options request, and checks the credential's origin against this request's <c>Origin</c>
    /// header. A circuit has neither. The redirect reopens the sheet on a fresh page with a fresh database context, so
    /// its next save does not fail on a stale concurrency stamp.
    /// </remarks>
    private static async Task<IResult> AddPasskeyAsync(HttpContext context,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] ILoggerFactory loggers)
    {
        var logger = loggers.CreateLogger(typeof(IdentityEndpoints));

        if (await RefuseIfAntiforgeryFailsAsync(context, antiforgery) is not null)
            return BackToPasskeys(context, "stale");

        var user = await userManager.GetUserAsync(context.User);
        if (user is null)
            return TypedResults.Redirect("/account/login");

        var form = await context.Request.ReadFormAsync();

        // What the browser said instead of a credential: the person cancelled, or the browser cannot.
        if (form["Passkey.Error"].ToString() is { Length: > 0 } error)
            return BackToPasskeys(context, error == "ErrorPasskeyFeaturesMissing" ? "unsupported" : "cancelled");

        var credentialJson = form["Passkey.CredentialJson"].ToString();
        if (string.IsNullOrWhiteSpace(credentialJson))
            return BackToPasskeys(context, "cancelled");

        // Checked here and not only by the sheet's disabled button, which is a courtesy to whoever renders it.
        if ((await userManager.GetPasskeysAsync(user)).Count >= MaxPasskeyCount)
            return BackToPasskeys(context, "limit");

        PasskeyAttestationResult attestation;
        try
        {
            attestation = await signInManager.PerformPasskeyAttestationAsync(credentialJson);
        }
        catch (InvalidOperationException)
        {
            // No ceremony underway: its state lives in the framework's short-lived two-factor cookie, which is
            // gone after five minutes at the device's prompt, after a second submission of the same form, or
            // after another ceremony in another tab replaced it. The framework throws for that; it is a retry.
            return BackToPasskeys(context, "expired");
        }

        if (!attestation.Succeeded)
        {
            logger.LogWarning("Adding a passkey for {UserId} failed attestation: {Reason}",
                user.Id, attestation.Failure.Message);
            return BackToPasskeys(context, "failed");
        }

        var passkey = attestation.Passkey;
        passkey.Name = form["Passkey.Name"].ToString().Trim() is { Length: > 0 } name
            ? name[..Math.Min(name.Length, 64)]
            : null;

        var added = await userManager.AddOrUpdatePasskeyAsync(user, passkey);
        if (!added.Succeeded)
        {
            logger.LogWarning("Adding a passkey for {UserId} was refused: {Errors}",
                user.Id, string.Join("; ", added.Errors.Select(e => $"{e.Code}: {e.Description}")));
            return BackToPasskeys(context, "refused");
        }

        return BackToPasskeys(context, "added");
    }

    private static IResult BackToPasskeys(HttpContext context, string status) =>
        TypedResults.Redirect(UriHelper.BuildRelative(
            context.Request.PathBase, "/", QueryString.Create([
                new KeyValuePair<string, string?>("dialog", "passkeys"),
                new KeyValuePair<string, string?>("status", status)
            ])));

    private static async Task<IResult> LinkExternalLoginAsync(
        HttpContext context,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromServices] IAntiforgery antiforgery,
        [FromForm] string provider)
    {
        if (await RefuseIfAntiforgeryFailsAsync(context, antiforgery) is { } refusal)
            return refusal;

        // Clear the existing external cookie to ensure a clean login process
        await context.SignOutAsync(IdentityConstants.ExternalScheme);

        var redirectUrl =
            UriHelper.BuildRelative(context.Request.PathBase, "/account/manage/link-external-login-callback");

        var properties = signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl,
            signInManager.UserManager.GetUserId(context.User));
        return TypedResults.Challenge(properties, [provider]);
    }

    private static async Task<IResult> LinkExternalLoginCallbackAsync(
        HttpContext context,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromServices] UserManager<ApplicationUser> userManager)
    {
        var user = await userManager.GetUserAsync(context.User);
        if (user is null)
        {
            return TypedResults.Redirect(GetRedirectUri("invalid-user"));
        }

        // The bootstrap administrator signs in with its password only (ADR010): linked to a directory identity, a
        // directory read took it for a leaver and archived the one account meant to work when the directory does not.
        if (SeededPrincipals.Contains(user.Id))
        {
            return TypedResults.Redirect(GetRedirectUri("seeded"));
        }

        var userId = await userManager.GetUserIdAsync(user);
        var info = await signInManager.GetExternalLoginInfoAsync(userId);
        if (info is null)
        {
            return TypedResults.Redirect(GetRedirectUri("invalid-link"));
        }

        var result = await userManager.AddLoginAsync(user, info);

        return TypedResults.Redirect(!result.Succeeded ? GetRedirectUri("invalid-link") : GetRedirectUri("linked"));

        string GetRedirectUri(string? status = null)
        {
            var baseUri = UriHelper.BuildRelative(context.Request.PathBase);
            var query = QueryString.Create("dialog", "external-logins");
            if (!string.IsNullOrEmpty(status))
            {
                query = query.Add("status", status);
            }

            return baseUri + query;
        }
    }

    private static async Task<IResult> RefreshSignInAsync(
        HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] SignInManager<ApplicationUser> signInManager,
        [FromQuery] string? returnUrl)
    {
        // Ensure the request is authenticated and the user exists
        var user = await userManager.GetUserAsync(context.User);
        if (user is null)
        {
            // Not authenticated; redirect to login page
            return TypedResults.Redirect("/account/login");
        }

        // Refresh the sign-in within an HTTP request so cookies/claims are updated properly
        await signInManager.RefreshSignInAsync(user);

        // Validate returnUrl: only allow local/relative paths
        var safeReturn = "/";
        if (!string.IsNullOrEmpty(returnUrl) && Uri.IsWellFormedUriString(returnUrl, UriKind.Relative) &&
            returnUrl.StartsWith('/'))
        {
            safeReturn = returnUrl;
        }

        return TypedResults.Redirect(safeReturn);
    }
}
