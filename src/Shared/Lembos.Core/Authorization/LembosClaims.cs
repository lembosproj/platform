namespace Lembos.Core.Authorization;

/// <summary>The claim types a Lembos access token carries for authorization.</summary>
/// <remarks>
/// In Core because both the Orchestrator and the browser apps read them. A second copy in the Portal would silently
/// stop hiding actions when a claim was renamed.
/// </remarks>
public static class LembosClaims
{
    /// <summary>One claim per permission the principal holds. Flat, per ADR006.</summary>
    public const string Permission = "permission";

    /// <summary>Present, with the value <c>true</c>, when the principal holds the administrator role.</summary>
    /// <remarks>
    /// It records where access came from, but nothing decides access on it. The administrator role holds every
    /// permission, so it passes a permission check like any other role.
    /// </remarks>
    public const string Admin = "admin";

    /// <summary>The value <see cref="Admin"/> carries when it is present at all.</summary>
    public const string AdminValue = "true";

    /// <summary>Who acted on the subject's behalf, as an RFC 8693 object. Present only on a delegated token.</summary>
    public const string Actor = "act";

    /// <summary>
    /// Who the subject has authorised to act for them (RFC 8693 §4.4). Present on a person's token once they
    /// have authorised an agent, and absent — meaning nobody — otherwise.
    /// </summary>
    /// <remarks>
    /// The token endpoint reads it when an exchange is requested, so the person's agreement is checked against the
    /// token they were issued, not against a store that may have changed since.
    /// </remarks>
    public const string MayAct = "may_act";
}
