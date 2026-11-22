using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Identity.Server.Endpoints;

internal static partial class AdminEndpoints
{
    /// <param name="Body">The finished MIME body, base64: handed to the relay as it is.</param>
    internal sealed record OwedMailResponse(string To, string Subject, string Body);

    /// <summary>A message this server owes, for the Notifier to send; 404 once it has been.</summary>
    private static async Task<IResult> ReadMailAsync(
        Guid id,
        [FromServices] ApplicationDbContext context,
        [FromServices] IDataProtectionProvider protection,
        CancellationToken cancellationToken)
    {
        var mail = await context.OutgoingMail.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);

        return mail is null
            ? Results.NotFound()
            : Results.Ok(new OwedMailResponse(mail.To, mail.Subject, Convert.ToBase64String(AccountMail.Body(protection, mail))));
    }

    /// <summary>
    /// Forgets a message once it is sent, or once it never will be, so a link that is a credential is not kept at rest
    /// longer than it is owed. Removing one already gone gives the same answer, because a retried send asks again.
    /// </summary>
    private static async Task<IResult> ForgetMailAsync(
        Guid id,
        [FromServices] ApplicationDbContext context,
        CancellationToken cancellationToken)
    {
        await context.OutgoingMail.Where(row => row.Id == id).ExecuteDeleteAsync(cancellationToken);

        return Results.NoContent();
    }
}
