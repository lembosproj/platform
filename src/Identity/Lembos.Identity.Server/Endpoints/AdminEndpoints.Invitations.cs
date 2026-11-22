using System.Text;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;

namespace Lembos.Identity.Server.Endpoints;

internal static partial class AdminEndpoints
{
    /// <param name="Id">
    /// Minted by the Orchestrator, which is where the invitation was issued. The account adopts it so that a
    /// token's <c>sub</c> names a row that exists on both sides.
    /// </param>
    internal sealed record InviteAccountRequest(Guid Id, string DisplayName, string Email);

    /// <summary>
    /// Creates the sign-in account an invitation implies, under the id the Orchestrator already used.
    /// </summary>
    /// <remarks>
    /// Idempotent by id, because the calling activity is delivered at least once: an account that already exists is
    /// reported rather than refused, and nothing on it is overwritten. Unlike the directory route, the address is not
    /// reconciled, because the invitation may already be accepted, and writing the address again would clear the
    /// confirmation that acceptance produced.
    /// </remarks>
    private static async Task<IResult> InviteAsync(
        [FromBody] InviteAccountRequest request,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] ILogger<ApplicationUser> logger)
    {
        if (await userManager.FindByIdAsync(request.Id.ToString()) is not null)
            return Results.Ok(new ProvisionAccountResponse(request.Id, Created: false));

        var taken = await userManager.FindByEmailAsync(request.Email);
        if (taken is not null)
        {
            // A different account already holds the address. Permanent, and reported as a conflict so the
            // activity fails without burning a retry budget on a decision that will not change.
            return Results.Problem(
                $"{request.Email} already belongs to account {taken.Id}.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var account = new ApplicationUser
        {
            Id = request.Id,
            UserName = request.Email,
            Email = request.Email,
            DisplayName = request.DisplayName,
            // Unconfirmed, and no password. Accepting the invitation is what proves the address and sets
            // one — which is also why this account cannot yet be signed into.
            EmailConfirmed = false,
            Status = UserStatus.Invited,
            Type = AccountType.Human
        };

        var created = await userManager.CreateAsync(account);
        if (!created.Succeeded)
            return Conflict(request.Id, created, "invite");

        logger.LogInformation("Created the invited account {AccountId}.", request.Id);

        return Results.Ok(new ProvisionAccountResponse(account.Id, Created: true));
    }

    /// <summary>Owes the invitation link, which the Notifier sends.</summary>
    /// <remarks>
    /// Separate from creating the account, because an email cannot be recalled: the caller decides at the last moment
    /// whether it is still owed. Refused once the account is past <c>Invited</c>, so a live account is never handed a
    /// fresh confirmation token.
    /// </remarks>
    private static async Task<IResult> SendInvitationAsync(
        Guid id,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] AccountMail email,
        [FromServices] PublicOriginResolver origin,
        [FromServices] ILogger<ApplicationUser> logger)
    {
        var account = await userManager.FindByIdAsync(id.ToString());
        if (account is null)
            return Results.NotFound();

        if (account.Status is not UserStatus.Invited)
        {
            logger.LogInformation(
                "No invitation sent to {AccountId}: the account is {Status} rather than Invited.",
                id, account.Status);

            return Results.NoContent();
        }

        var token = await userManager.GenerateEmailConfirmationTokenAsync(account);
        token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

        var link = QueryHelpers.AddQueryString(
            new Uri(origin.Resolve(), "/account/accept-invite").ToString(),
            new Dictionary<string, string?>
            {
                ["userId"] = account.Id.ToString(),
                ["token"] = token
            });

        await email.SendInvitationAsync(account, link);

        logger.LogInformation("Owed an invitation to {AccountId}.", id);

        return Results.NoContent();
    }
}
