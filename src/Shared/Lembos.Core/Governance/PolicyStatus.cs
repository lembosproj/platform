namespace Lembos.Core.Governance;

/// <remarks>
/// Three states rather than an on/off flag, because a suspended policy is expected back and an archived one is not.
/// </remarks>
public enum PolicyStatus
{
    /// <summary>Evaluated against every intent its scope covers.</summary>
    Active = 1,

    /// <summary>Temporarily not evaluated, for example to quiet a noisy guardrail during an incident.</summary>
    Suspended = 2,

    /// <summary>Retired. Not evaluated, and not expected to return.</summary>
    Archived = 3
}
