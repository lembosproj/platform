using Lembos.Identity.Server.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Identity.Server.Endpoints;

internal static partial class AdminEndpoints
{
    /// <param name="DirectorySourced">
    /// Whether a directory owns this account's details. Reported rather than filtered out, so a caller can tell
    /// "nothing to do" from "not mine to change".
    /// </param>
    internal sealed record AccountProfileResponse(
        Guid Id,
        string? Email,
        string? DisplayName,
        bool DirectorySourced);

    internal sealed record UpdateProfileRequest(string DisplayName, string Email);

    /// <summary>Every person's account, with the two fields the Orchestrator also holds.</summary>
    /// <remarks>
    /// The whole population in one response, because reconciliation compares two sets. Unpaged, because the
    /// self-managed mode it serves invites people one at a time.
    /// </remarks>
    private static async Task<IResult> ListProfilesAsync([FromServices] ApplicationDbContext context)
    {
        var profiles = await context.Users
            .Where(user => user.Type == AccountType.Human)
            .Select(user => new AccountProfileResponse(
                user.Id,
                user.Email,
                user.DisplayName,
                user.DirectoryProvider != null))
            .ToListAsync();

        return Results.Ok(profiles);
    }

    /// <summary>Writes the Orchestrator's name and address onto the Identity account.</summary>
    /// <remarks>
    /// A reconciliation, not an event: the caller pushes the authoritative record, so a repeat is safe and a missed run
    /// is corrected by the next one. The user name moves with the address, because people sign in by email.
    /// </remarks>
    /// <param name="concurrencyToken">
    /// The concurrency token of the Orchestrator's record of this person that the push was read at.
    /// </param>
    private static async Task<IResult> UpdateProfileAsync(
        Guid id,
        [FromBody] UpdateProfileRequest request,
        [FromQuery] long? concurrencyToken,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] ApplicationDbContext context,
        [FromServices] ILogger<ApplicationUser> logger)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.DisplayName))
            return Results.BadRequest("A display name and an email address are required.");

        return await WithAccountAsync(
            id, userManager, context, account => ReconcileProfileAsync(account, request, concurrencyToken, userManager, logger));
    }

    private static async Task<IResult> ReconcileProfileAsync(
        ApplicationUser account,
        UpdateProfileRequest request,
        long? concurrencyToken,
        UserManager<ApplicationUser> userManager,
        ILogger<ApplicationUser> logger)
    {
        var id = account.Id;

        // Machines have no profile to reconcile: their name is configuration and their "address" does not
        // exist, so accepting one here would be writing a person's shape onto a client credential.
        if (account.Type is AccountType.Service)
            return Results.Problem(
                "Service accounts have no profile to reconcile.",
                statusCode: StatusCodes.Status409Conflict);

        // The directory owns these fields for an account it provisioned, and the sync already carries its
        // values to both sides. Accepting a push here would let the two reconcilers fight, with the winner
        // decided by which ran last — so the one without authority is refused rather than ordered.
        if (account.DirectoryProvider is { Length: > 0 } provider)
            return Results.Problem(
                $"'{provider}' owns this account's details; they cannot be set from the platform.",
                statusCode: StatusCodes.Status409Conflict);

        if (IsOvertaken(account, concurrencyToken))
            return Overtaken(account, concurrencyToken, logger);

        var took = TakeConcurrencyToken(account, concurrencyToken);

        if (string.Equals(account.DisplayName, request.DisplayName, StringComparison.Ordinal)
            && string.Equals(account.Email, request.Email, StringComparison.OrdinalIgnoreCase))
        {
            // Already agrees. Returning without a write keeps a reconciliation run from touching every row it
            // looked at, which is what makes "what changed last night" answerable from the account's own
            // stamps rather than from the reconciler's logs. Written only to take a newer token, which is
            // once per change to the person.
            if (!took)
                return Results.NoContent();

            var recorded = await userManager.UpdateAsync(account);
            return recorded.Succeeded ? Results.NoContent() : Conflict(id, recorded, "update");
        }

        account.DisplayName = request.DisplayName;

        // Only when it actually differs. SetEmailAsync is not a setter — it clears EmailConfirmed as a side
        // effect — so calling it for a person whose *name* drifted would silently unconfirm an address nobody
        // touched. That is not cosmetic: this server sets SignIn.RequireConfirmedAccount, so a reconciliation
        // run would have locked out everybody it examined. It did, in a test run, starting with the
        // administrator — and the symptom was "the username or password is invalid" at the token endpoint,
        // which reads as a broken password rather than as a reconciler that had touched the account.
        if (!string.Equals(account.Email, request.Email, StringComparison.OrdinalIgnoreCase))
        {
            var confirmed = account.EmailConfirmed;

            // The username moves with the address. Email is what this platform signs people in by, so updating
            // one and not the other leaves somebody with a new address on their profile and an old one to type.
            var renamed = await userManager.SetUserNameAsync(account, request.Email);
            if (!renamed.Succeeded)
                return Conflict(id, renamed, "rename");

            var readdressed = await userManager.SetEmailAsync(account, request.Email);
            if (!readdressed.Succeeded)
                return Conflict(id, readdressed, "readdress");

            // Carried over rather than re-derived. The address came from the platform's own records — set by
            // an administrator who invited this person in the first place — so a confirmed account stays
            // confirmed and an unconfirmed one stays unconfirmed. Downgrading here would lock the person out
            // of an account they never asked to change; upgrading would assert a proof nobody produced.
            account.EmailConfirmed = confirmed;
        }

        var updated = await userManager.UpdateAsync(account);
        if (!updated.Succeeded)
            return Conflict(id, updated, "update");

        logger.LogInformation("Reconciled {AccountId}'s profile from the platform's records.", id);

        return Results.NoContent();
    }
}
