using System.ComponentModel.DataAnnotations;

namespace Lembos.Identity.Server.Infrastructure.Data;

/// <summary>
/// One browser's sign-in to this server: what the account page lists as a session, and what ending one ends.
/// </summary>
/// <remarks>
/// A cookie alone cannot be ended one browser at a time: only moving the security stamp ends it, and that ends them
/// all. The row's id travels in the cookie as the <c>sid</c> claim, the cookie is accepted only while the row is live,
/// and the tokens applications get from it are tied to it (SignedInSessions).
/// <para>
/// The browser and address let a person tell their own laptop from somebody else's. They are shown only to the person,
/// and go with the row once the session ends.
/// </para>
/// </remarks>
public class BrowserSession
{
    /// <summary>The <c>sid</c> claim the session's cookie carries.</summary>
    [MaxLength(32)]
    public required string Id { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset SignedInAt { get; set; }

    /// <summary>When the cookie was last presented, to the nearest few minutes.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>When the person signed it out, or it was signed out for them. Null while it lasts.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>
    /// How the person proved who they were: "Password", "Password and code", "Passkey", or a provider.
    /// </summary>
    [MaxLength(64)]
    public string? Method { get; set; }

    [MaxLength(512)]
    public string? UserAgent { get; set; }

    [MaxLength(64)]
    public string? Address { get; set; }
}
