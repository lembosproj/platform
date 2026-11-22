using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Endpoints;

internal static partial class AdminEndpoints
{
    /// <param name="ExternalId">
    /// The directory's identifier for this person, stored as the external login's provider key. Someone who already
    /// signed in through the same provider is matched by it rather than duplicated, so the sync is idempotent.
    /// </param>
    internal sealed record ProvisionAccountRequest(
        string Provider,
        string ExternalId,
        string Email,
        string DisplayName);

    internal sealed record ProvisionAccountResponse(Guid Id, bool Created);

    internal sealed record ProvisionedAccountResponse(Guid Id, string ExternalId, string Status);

    /// <summary>
    /// Every account provisioned from a given directory, with the external id it was provisioned against.
    /// </summary>
    /// <remarks>
    /// The mapping from a directory member to an account lives here, in the external login table, so this is how a sync
    /// finds leavers. Archived accounts are included, so that a run does not archive them again. Seeded principals are
    /// left out: no sync manages them (ADR007), and the bootstrap administrator, listed here, was archived as a leaver.
    /// </remarks>
    internal static async Task<IResult> ListAsync(
        [FromQuery] string provider,
        [FromServices] ApplicationDbContext context)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return Results.BadRequest("A provider is required.");

        // Read through the login table rather than through UserManager, which offers no way to ask "every
        // user with a login from this provider" without loading every user and querying each one.
        var accounts = await (
            from login in context.UserLogins
            join user in context.Users on login.UserId equals user.Id
            where login.LoginProvider == provider && user.Type == AccountType.Human
            select new ProvisionedAccountResponse(user.Id, login.ProviderKey, user.Status.ToString()))
            .ToListAsync();

        return Results.Ok(accounts.Where(account => !SeededPrincipals.Contains(account.Id)).ToList());
    }

    /// <summary>Creates the account for a directory member, or returns the one that already represents them.</summary>
    /// <remarks>
    /// Identity mints the id here and the Orchestrator adopts it, because whoever creates the principal owns its id
    /// (ADR007).
    /// </remarks>
    internal static async Task<IResult> ProvisionAsync(
        [FromBody] ProvisionAccountRequest request,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] ApplicationDbContext context,
        [FromServices] ILogger<ApplicationUser> logger)
    {
        if (string.IsNullOrWhiteSpace(request.Provider) || string.IsNullOrWhiteSpace(request.ExternalId))
            return Results.BadRequest("A provider and an external id are required.");

        // The external login is the mapping, and it is the one ASP.NET Identity already maintains for every
        // sign-in — so a person who self-registered before this existed is found, not duplicated.
        if (await userManager.FindByLoginAsync(request.Provider, request.ExternalId) is { } found)
        {
            // Not adopted: the directory would take over the name, the address and the owner of an account no sync
            // manages (ADR007).
            if (SeededPrincipals.Contains(found.Id))
                return Results.Problem(
                    $"The directory member {request.ExternalId} is linked to a seeded account, which no directory manages. "
                    + "Remove that external login from the account.",
                    statusCode: StatusCodes.Status409Conflict);

            return await WithAccountAsync(
                found.Id, userManager, context, existing => AdoptAsync(existing, request, userManager));
        }

        var (account, failure) = await DirectoryAccounts.CreateAsync(
            userManager,
            new UserLoginInfo(request.Provider, request.ExternalId, request.Provider),
            request.Email,
            request.DisplayName,
            logger);

        if (account is null)
            return Results.Problem(failure, statusCode: StatusCodes.Status409Conflict);

        return Results.Ok(new ProvisionAccountResponse(account.Id, Created: true));
    }

    /// <summary>
    /// Brings the account a directory member already has up to date with what the directory says of them now.
    /// </summary>
    private static async Task<IResult> AdoptAsync(
        ApplicationUser existing,
        ProvisionAccountRequest request,
        UserManager<ApplicationUser> userManager)
    {
        // Adopted, not merely recognised. Someone who signed in through this provider before the
        // directory was authoritative has the login row but no source stamp, and from the first sync
        // onwards the directory owns them — so the guards have to apply to them too. Without this they
        // would be the one population able to unlink and keep a local password.
        if (!string.Equals(existing.DirectoryProvider, request.Provider, StringComparison.Ordinal))
            existing.DirectoryProvider = request.Provider;

        // Brought up to date, rather than merely found. This used to return early, which was right while
        // the directory told us only that somebody exists; it now also tells us their real name and
        // address, and those change while a person stays the same. The directory owns both in this mode,
        // so an account still carrying the handle it was provisioned under is simply stale.
        if (!string.Equals(existing.DisplayName, request.DisplayName, StringComparison.Ordinal))
            existing.DisplayName = request.DisplayName;

        if (!string.Equals(existing.Email, request.Email, StringComparison.OrdinalIgnoreCase))
        {
            var renamed = await userManager.SetUserNameAsync(existing, request.Email);
            if (!renamed.Succeeded)
                return Conflict(existing.Id, renamed, "rename");

            var readdressed = await userManager.SetEmailAsync(existing, request.Email);
            if (!readdressed.Succeeded)
                return Conflict(existing.Id, readdressed, "readdress");

            // Re-asserted, because SetEmailAsync clears it and the directory is the proof — the same
            // reason the address is confirmed when the account is created. Leaving it cleared would
            // lock the person out at the next sign-in, since this server requires a confirmed account.
            existing.EmailConfirmed = true;
        }

        var updated = await userManager.UpdateAsync(existing);
        if (!updated.Succeeded)
            return Conflict(existing.Id, updated, "update");

        return Results.Ok(new ProvisionAccountResponse(existing.Id, Created: false));
    }

    /// <summary>Retires an account. Archived rather than deleted, so the audit trail it authored survives.</summary>
    /// <remarks>
    /// The status is written first, and its result checked, because every later decision reads it. The tokens are
    /// revoked next, so the sessions the person already holds end too. If the revocation fails, the account is still
    /// archived and refused everywhere: only the immediacy is lost.
    /// </remarks>
    /// <param name="concurrencyToken">
    /// The concurrency token of the Orchestrator's record of this person that the push was read at.
    /// </param>
    internal static async Task<IResult> ArchiveAsync(
        Guid id,
        [FromQuery] long? concurrencyToken,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] ApplicationDbContext context,
        [FromServices] IOpenIddictTokenManager tokens,
        [FromServices] IOpenIddictAuthorizationManager authorizations,
        [FromServices] ILogger<ApplicationUser> logger,
        CancellationToken cancellationToken)
    {
        var overtaken = false;

        var archived = await WithAccountAsync(id, userManager, context, async account =>
        {
            // Machines are refused here. A service account is retired by removing its configuration entry, and
            // letting the directory sync archive one would mean a person leaving could disable an integration.
            if (account.Type is AccountType.Service)
                return Results.Problem("Service accounts are not managed through this endpoint.",
                    statusCode: StatusCodes.Status409Conflict);

            // Nor seeded principals, which no sync manages (ADR007): archived here, nothing could restore them.
            if (SeededPrincipals.Contains(account.Id))
                return Results.Problem("Seeded accounts are not managed through this endpoint.",
                    statusCode: StatusCodes.Status409Conflict);

            overtaken = IsOvertaken(account, concurrencyToken);
            if (overtaken)
                return Overtaken(account, concurrencyToken, logger);

            TakeConcurrencyToken(account, concurrencyToken);
            account.Status = UserStatus.Disabled;

            // Checked, like every other write on this surface. Discarding it reported success to the directory
            // sync for an account that a concurrency-stamp clash had left active — and a leaver the sync believes
            // it has already retired is one it will not try again.
            var updated = await userManager.UpdateAsync(account);
            return updated.Succeeded ? Results.NoContent() : Conflict(id, updated, "archive");
        });

        // Nothing archived means nothing to revoke: a push read before this person was restored is not a reason to end
        // the sessions they have had since.
        if (archived is not NoContent || overtaken)
            return archived;

        var subject = id.ToString();
        var revokedTokens = 0;
        var revokedGrants = 0;

        // Access and refresh tokens first, then the authorizations that would let new ones be minted against
        // a consent the person gave while they still worked here.
        await foreach (var token in tokens.FindBySubjectAsync(subject, cancellationToken))
        {
            if (await tokens.TryRevokeAsync(token, cancellationToken))
                revokedTokens++;
        }

        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, cancellationToken))
        {
            if (await authorizations.TryRevokeAsync(authorization, cancellationToken))
                revokedGrants++;
        }

        logger.LogInformation(
            "Archived {AccountId}; revoked {TokenCount} token(s) and {GrantCount} authorization(s).",
            id, revokedTokens, revokedGrants);

        return Results.NoContent();
    }

    /// <summary>Lets an archived account sign in again.</summary>
    /// <remarks>
    /// The revoked tokens stay revoked, so the person signs in again. An account already active is reported as restored
    /// rather than refused, because the calling workflow may deliver its activity twice, even twice at once.
    /// </remarks>
    /// <param name="concurrencyToken">
    /// The concurrency token of the Orchestrator's record of this person that the push was read at.
    /// </param>
    internal static Task<IResult> RestoreAsync(
        Guid id,
        [FromQuery] long? concurrencyToken,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] ApplicationDbContext context,
        [FromServices] ILogger<ApplicationUser> logger) =>
        WithAccountAsync(id, userManager, context, async account =>
        {
            if (account.Type is AccountType.Service)
                return Results.Problem("Service accounts are not managed through this endpoint.",
                    statusCode: StatusCodes.Status409Conflict);

            if (IsOvertaken(account, concurrencyToken))
                return Overtaken(account, concurrencyToken, logger);

            var took = TakeConcurrencyToken(account, concurrencyToken);

            // An invited account is not closed, so there is nothing to restore — and activating it would refuse the
            // invitation still owed: a person's profile sync restores whoever is not archived, and it can land between
            // the account being created and its invitation being sent.
            if (account.Status is UserStatus.Active or UserStatus.Invited)
            {
                if (!took)
                    return Results.NoContent();

                var recorded = await userManager.UpdateAsync(account);
                return recorded.Succeeded ? Results.NoContent() : Conflict(id, recorded, "restore");
            }

            // Back to Active rather than to whatever it was before. An archived account that had never been
            // activated has already been provisioned and has an account to sign into, so leaving it Invited
            // would mean restoring somebody into a state they can no longer leave.
            account.Status = UserStatus.Active;

            var updated = await userManager.UpdateAsync(account);
            if (!updated.Succeeded)
                return Conflict(id, updated, "restore");

            logger.LogInformation("Restored {AccountId}.", id);

            return Results.NoContent();
        });
}
