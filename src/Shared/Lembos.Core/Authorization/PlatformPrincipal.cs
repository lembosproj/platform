namespace Lembos.Core.Authorization;

/// <summary>The platform acting as itself — reconciliation, seeding, and the platform Worker's activities.</summary>
/// <remarks>
/// A named principal, not a null actor, because every audited entity's <c>CreatedById</c> is a real foreign key. Its id
/// is in the same low range as the built-in administrator's, so it never collides with a generated one.
/// </remarks>
public static class PlatformPrincipal
{
    public static readonly Guid Id = Guid.Parse("00000000-0000-0000-0000-000000000002");

    public static readonly string Name = "Lembos Platform";

    public static readonly string Description = "The platform itself: sets up the installation and keeps it running.";
}
