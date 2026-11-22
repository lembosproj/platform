namespace Lembos.Core.Infrastructure;

/// <summary>Whether the platform could reach this target the last time it tried.</summary>
/// <remarks>
/// An observation, not content, so it stays writable, as <c>BlueprintVersionAvailability</c> does. A connection that
/// fails today after working yesterday was not reconfigured. Something outside changed.
/// </remarks>
public enum VerificationStatus
{
    /// <summary>Never attempted.</summary>
    Unknown = 0,

    /// <summary>The credential authenticated and the target answered.</summary>
    Reachable = 1,

    /// <summary>The target answered and rejected the credential.</summary>
    Unauthorized = 2,

    /// <summary>Nothing answered.</summary>
    Unreachable = 3,

    /// <summary>Something answered, but not what the connection claims is there.</summary>
    Misconfigured = 4
}
