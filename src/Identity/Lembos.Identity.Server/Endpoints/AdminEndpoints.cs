using System.Runtime.ExceptionServices;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.ServiceDefaults.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Validation.AspNetCore;

namespace Lembos.Identity.Server.Endpoints;

/// <summary>Account lifecycle, for the Directory Synchronizer, and account email, for the Notifier.</summary>
/// <remarks>
/// This surface creates accounts, so three things guard it:
/// <list type="number">
/// <item>a bearer token carrying <see cref="InternalPermissionNames.Directory.Accounts"/>, which only the Provisioner
/// role holds and no person is granted;</item>
/// <item>the validation scheme named explicitly, because this host's default is the Blazor cookie, which would answer
/// 302 where 401 is meant;</item>
/// <item>a listener that is not published externally.</item>
/// </list>
/// The listener is defence in depth, not the authorization mechanism.
/// </remarks>
internal static partial class AdminEndpoints
{
    public static IEndpointConventionBuilder MapAdminEndpoints(
        this IEndpointRouteBuilder endpoints,
        IdentityServerConfig configuration)
    {
        if (configuration.Internal.Port is null)
        {
            // Said out loud, because the alternative is silence. With no internal port configured the
            // filter below is never added, so this surface — the one route group in the platform that
            // *creates* accounts — is served on whatever listener user traffic arrives on. The permission
            // gate still holds and no person is granted it, so this is a loss of defence in depth rather than
            // an open door; but it is a deployment decision, and one nobody is currently told they have made.
            endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(AdminEndpoints).FullName!)
                .LogWarning(
                    "No internal port is configured ({Section}:Port), so /admin/accounts and /admin/mail are served "
                    + "on the public listener. Authorization still applies; the network boundary does not.",
                    "Internal");
        }

        var group = Guarded(endpoints.MapGroup("/admin/accounts"), InternalPermissionNames.Directory.Accounts, configuration);

        // ── Account email ──
        //
        // Read by the Notifier, which sends it, and by nothing else: each message carries a link that opens the account
        // it names. Its own group for its own permission — an account's sender is not its provisioner.
        var mail = Guarded(endpoints.MapGroup("/admin/mail"), InternalPermissionNames.Notifications.AccountMail, configuration);
        mail.MapGet("/{id:guid}", ReadMailAsync);
        mail.MapDelete("/{id:guid}", ForgetMailAsync);

        group.MapGet("", ListAsync);
        group.MapPost("", ProvisionAsync);
        group.MapPost("/{id:guid}/archive", ArchiveAsync);
        group.MapPost("/{id:guid}/restore", RestoreAsync);

        // ── Invitation ──
        //
        // The self-managed counterpart of the directory route above, and different in three ways that all
        // follow from who originated the person. An invitation starts in the Orchestrator, so the account
        // adopts an id it is given rather than minting one (ADR007); it starts Invited rather than Active,
        // because nobody has proved they can read the address yet; and the address is unconfirmed, because
        // the confirmation link is the invitation.
        group.MapPost("/invited", InviteAsync);
        group.MapPost("/{id:guid}/invitation", SendInvitationAsync);

        // ── Authority ──
        //
        // What a person may do is decided by the Orchestrator and enforced from the claims Identity issues,
        // so the two have to agree about both halves: which roles somebody holds, and what each role grants.
        // Neither had a route, which is why a role change reached the Orchestrator's own API and stopped
        // there — the token kept saying what it said when it was minted.
        //
        // Both are replace-whole rather than add-and-remove. The caller holds the entire set, so sending it
        // whole is one request with one outcome, where a diff applied as N grants and M revokes is a
        // sequence that can stop halfway and leave somebody holding authority nobody chose.
        group.MapPut("/{id:guid}/roles", ReplaceRolesAsync);
        group.MapPut("/roles/{id:guid}", SyncRoleAsync);

        // ── A team's machine ──
        //
        // One route for the whole of it — account, roles, status and the OAuth client — because the caller
        // holds the whole of it and sends it whole, for the reason the role routes are replace-whole. The
        // credential travels with it when there is a new one, which is the only time it travels at all.
        group.MapPut("/service/{id:guid}", SyncServiceAccountAsync);

        // ── Profile reconciliation ──
        //
        // In self-managed mode the Orchestrator owns a person's name and address and Identity holds its own
        // copy for the "name" claim and for sign-in. Nothing propagated a change, so renaming somebody left
        // Identity issuing the old name indefinitely. These two routes are what the drift
        // reconciler reads and writes; in directory-sourced mode the question does not arise, and the write
        // refuses.
        group.MapGet("/profiles", ListProfilesAsync);
        group.MapPut("/{id:guid}/profile", UpdateProfileAsync);

        // ── The directory these accounts come from ──
        //
        // How its last read went, from the sync, so a sign-in it has not provisioned yet can be told whether an account
        // is on its way. Under this group for its port and its permission: it is the same caller, about the same accounts.
        group.MapPut("/directory", RecordDirectoryStatusAsync);

        return group;
    }

    /// <summary>
    /// A route group on the management surface: one permission, its own listener, and JSON answers only.
    /// </summary>
    private static RouteGroupBuilder Guarded(
        RouteGroupBuilder group,
        string permission,
        IdentityServerConfig configuration)
    {
        group.RequireAuthorization(Policy(permission))
            // Antiforgery guards cookie-authenticated form posts against a browser being tricked into
            // submitting them. These are bearer-authenticated calls from a machine with no cookie to ride
            // on, so there is nothing for CSRF to exploit — and leaving it on rejects every call with a 400
            // before the authorization or port checks are ever reached.
            .DisableAntiforgery();

        // ── Status code pages off, for the whole surface ──
        //
        // UseStatusCodePagesWithReExecute re-runs a bodyless 4xx against the /not-found Razor page, keeping
        // the original method. A POST re-executed against a component endpoint then meets Blazor's own
        // antiforgery requirement — which the group's DisableAntiforgery above does not reach, because that
        // is a different endpoint — and the caller is answered 400 "A valid antiforgery token was not
        // provided" for a request that was never about a token.
        //
        // It turned every "no such account" on this surface into an antiforgery error. The Identity sync
        // reads that as a refusal, because a 4xx here is raised non-retryable, and the workflow fails for
        // good: ten of them did, on a sync racing the provisioning that was about to create the account it
        // was looking for. The absorbing branches in IdentitySyncActivities were unreachable — no 404 ever
        // survived the pipeline to be absorbed.
        //
        // Hoisted from the port filter below, which was disabling this for its own 404 and documented why.
        // The reasoning was never specific to that one response: this is a JSON surface for one machine
        // caller, and re-executing an HTML page for any of its answers is wrong the same way each time — an
        // unhandled exception's included.
        group.AddEndpointFilter(AnswerAsJsonAsync);

        if (configuration.Internal.Port is { } internalPort)
        {
            // Gated on the port the connection actually arrived on, not on RequireHost.
            //
            // RequireHost matches the Host header, which the caller writes — so a request reaching the
            // public listener with a forged header would pass it. Connection.LocalPort is a property of the
            // socket and cannot be set by the client, which makes this an actual boundary rather than a
            // convention that looks like one.
            //
            // 404 rather than 403: on the public listener this surface should not appear to exist at all.
            group.AddEndpointFilter(async (context, next) =>
            {
                if (context.HttpContext.Connection.LocalPort == internalPort)
                    return await next(context);

                // Reaches the caller as a 404 because the filter above already opted this surface out of the
                // status-code pages. Without that it would arrive as a 400 from the /not-found page's own
                // antiforgery check, and read as a malformed request rather than as a route that does not
                // exist here.
                return Results.NotFound();
            });
        }

        return group;
    }

    private static AuthorizationPolicy Policy(string permission) =>
        new AuthorizationPolicyBuilder(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
            .RequireAuthenticatedUser()
            .AddRequirements(new PermissionRequirement(permission))
            .Build();

    /// <summary>Keeps every answer on the management surface the surface's own: JSON, never a page.</summary>
    /// <remarks>
    /// The exception handler re-executes /error with the original method, so a PUT would meet that page as a 405. The
    /// Identity sync treats a 405 as final and ends the workflow, while it retries a 500.
    /// </remarks>
    internal static async ValueTask<object?> AnswerAsJsonAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Features.Get<IStatusCodePagesFeature>()?.Enabled = false;

        try
        {
            return await next(context);
        }
        catch (Exception failure) when (!http.RequestAborted.IsCancellationRequested)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(AdminEndpoints).FullName!)
                .LogError(failure, "{Method} {Path} failed.", http.Request.Method, http.Request.Path);

            return Results.Problem(
                "Identity failed on this request; its log says why.",
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    // ── Pushes, and the concurrency token each was read at ──

    /// <summary>
    /// Whether a push read at <paramref name="concurrencyToken"/> is older than one this account already took.
    /// </summary>
    /// <remarks>
    /// See <see cref="ApplicationUser.SyncedConcurrencyToken"/>. A push that names no token is not compared: it does
    /// not come from a sync, and it says what its caller means now.
    /// </remarks>
    private static bool IsOvertaken(ApplicationUser account, long? concurrencyToken) => concurrencyToken < account.SyncedConcurrencyToken;

    /// <summary>Takes the concurrency token a push was read at, when it is newer than any the account took.</summary>
    /// <returns>Whether it took the token.</returns>
    /// <remarks>
    /// A push that changes nothing else still takes the token, and it is written. Otherwise an older push, read between
    /// the two, could still change the account.
    /// </remarks>
    private static bool TakeConcurrencyToken(ApplicationUser account, long? concurrencyToken)
    {
        if (concurrencyToken is not { } read || read <= account.SyncedConcurrencyToken)
            return false;

        account.SyncedConcurrencyToken = read;
        return true;
    }

    /// <summary>A push overtaken by a newer one: done for its caller, and nothing written.</summary>
    private static IResult Overtaken(ApplicationUser account, long? concurrencyToken, ILogger logger)
    {
        logger.LogInformation(
            "Skipped a push to {AccountId} read at concurrency token {ConcurrencyToken}: it has already taken {Held}.",
            account.Id, concurrencyToken, account.SyncedConcurrencyToken);

        return Results.NoContent();
    }

    // ── Writes two requests may race ──

    /// <summary>How many times an account write is decided again after losing a race.</summary>
    private const int ClashAttempts = 3;

    /// <summary>
    /// A refusal, answered as a conflict. It is marked as a lost race when a rival write explains it, so
    /// <see cref="WithAccountAsync"/> can decide the write again.
    /// </summary>
    /// <remarks>
    /// A rival shows in one of three ways: the account's concurrency stamp refused the save, or the role was granted
    /// (<c>UserAlreadyInRole</c>) or revoked (<c>UserNotInRole</c>) between this request's read and its write. Read
    /// again, the account holds what the rival wrote, and the attempt finds nothing left to do. Answered as a refusal
    /// instead, the role push a sync delivers twice failed its activity on a role the person already held.
    /// </remarks>
    private static IResult Conflict(Guid id, IdentityResult result, string operation)
    {
        var problem = Results.Problem(
            $"Could not {operation} {id}: " + string.Join("; ", result.Errors.Select(error => error.Description)),
            statusCode: StatusCodes.Status409Conflict);

        return result.Errors.Any(error => error.Code is nameof(IdentityErrorDescriber.ConcurrencyFailure)
                or nameof(IdentityErrorDescriber.UserAlreadyInRole) or nameof(IdentityErrorDescriber.UserNotInRole))
            ? new Clash(problem)
            : problem;
    }

    /// <summary>
    /// Runs <paramref name="attempt"/> against the account as stored, and again from a fresh read when another
    /// request saved it in between.
    /// </summary>
    /// <remarks>
    /// The syncs that send these writes are delivered at least once, so the same action can arrive twice at once.
    /// ASP.NET Identity refuses the second save on its concurrency stamp, and a sync would read that 409 as a refusal.
    /// Read again, the account shows what the first request wrote, and the attempt usually finds nothing left to do.
    /// <para>
    /// The whole change tracker is cleared: a role grant the losing attempt staged would otherwise be added twice.
    /// </para>
    /// </remarks>
    internal static async Task<IResult> WithAccountAsync(
        Guid id,
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext context,
        Func<ApplicationUser, Task<IResult>> attempt)
    {
        for (var tries = 1; ; tries++)
        {
            if (await userManager.FindByIdAsync(id.ToString()) is not { } account)
                return Results.NotFound();

            var outcome = await attempt(account);

            if (outcome is not Clash clash)
                return outcome;

            if (tries == ClashAttempts)
            {
                // A store error that kept recurring was not a race after all, and is answered as the failure it is.
                if (clash.Cause is { } cause)
                    ExceptionDispatchInfo.Throw(cause);

                return clash.Problem;
            }

            context.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// A conflict with a rival write: answered as the conflict it carries wherever it is not retried.
    /// </summary>
    /// <param name="Cause">The store's error, when the rival was seen as one rather than as a stale stamp.</param>
    private sealed record Clash(IResult Problem, Exception? Cause = null) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => Problem.ExecuteAsync(httpContext);
    }
}
