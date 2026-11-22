using System.ComponentModel.DataAnnotations;

namespace Lembos.Identity.Server.Infrastructure.Data;

/// <summary>
/// A message this server owes somebody (an invitation, an address confirmation, a password reset) until the Worker has
/// sent it.
/// </summary>
/// <remarks>
/// Stored rather than handed to a workflow, because its link opens the account it names, and anyone who reads a
/// workflow's history sees its arguments. The body is protected at rest. Who it goes to and its subject are not, so a
/// stuck message can be identified.
/// </remarks>
public class OutgoingMail
{
    [Key]
    public Guid Id { get; set; }

    [MaxLength(256)]
    public required string To { get; set; }

    [MaxLength(256)]
    public required string Subject { get; set; }

    /// <summary>The finished MIME body, HTML and text, protected (see <c>AccountMail</c>).</summary>
    public required string ProtectedBody { get; set; }

    /// <summary>In UTC.</summary>
    /// <remarks>Not an offset: the prune compares it in SQL, which SQLite cannot do for one.</remarks>
    public DateTime CreatedAt { get; set; }
}
