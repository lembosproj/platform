namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How a service account acts and where it reaches, in the words the list and the detail page both use.
/// </summary>
/// <remarks>
/// The words are written once, because the two pages show the same two facts. A list that said "Delegated" beside a
/// detail page that said "On behalf of a person" would look like two different properties.
/// </remarks>
public static class ServiceAccountVocabulary
{
    /// <summary>Whether it may act unattended, or only with a person behind it (ADR006).</summary>
    public static string Acts(bool requiresDelegation) =>
        requiresDelegation ? "Only for a person" : "On its own";

    /// <summary>What it may reach, which for a machine is a grant rather than a membership (ADR006).</summary>
    /// <remarks>
    /// Unbounded reach is named for what it is, not counted. The platform's own principal holds no grants at all, and
    /// "0 groups" beside it would say that it reaches nothing when it reaches everything. The same applies to an
    /// account granted the whole organisation, whose subtree grants are kept but are not in force.
    /// </remarks>
    public static string Reach(bool hasUnboundedReach, bool reachesWholeOrganization, int scopeCount) =>
        hasUnboundedReach ? "Everything"
        : reachesWholeOrganization ? "Whole organisation"
        : scopeCount switch
        {
            0 => "Nothing owned",
            1 => "1 group subtree",
            _ => $"{scopeCount} group subtrees"
        };

    /// <summary>The sentence behind <see cref="Acts"/>, for the reader who wants the consequence.</summary>
    public static string ExplainActs(bool requiresDelegation) =>
        requiresDelegation
            ? "Its own token carries no authority. It acts only by exchanging it for one naming a person, and then holds the intersection of its permissions and theirs."
            : "Acts on its own authority, with the roles below, for work nobody is waiting on.";

    /// <summary>
    /// Who answers for it: the platform, for an account it declares, or the team that created it.
    /// </summary>
    /// <remarks>
    /// This is shown in the owner column, not as a separate "built-in" flag. The question a reader of the list asks is
    /// "whose is this", and "the platform" is the whole answer for a declared account.
    /// </remarks>
    public static string Owner(bool isDeclared, string? ownerGroupName) =>
        isDeclared ? "The platform" : ownerGroupName ?? "A deleted group";

    /// <summary>
    /// Whether its credential is usable yet, in the words the list and the page both use.
    /// </summary>
    /// <remarks>
    /// Null when there is nothing to say. A declared account's credential is configuration that Identity reads at
    /// start, and an owned account whose last credential was confirmed needs no caption beside its name.
    /// </remarks>
    public static string? Credential(bool isDeclared, bool awaitsProvisioning) =>
        !isDeclared && awaitsProvisioning ? "Credential pending" : null;

    /// <summary>The sentence behind <see cref="Credential"/>.</summary>
    public const string ExplainPending =
        "Identity has not confirmed holding its newest key yet. A token request signed with it is refused until it has — usually a few seconds after the key was minted.";
}

/// <summary>
/// What a team is given once: the client id and, when the platform minted the pair, the private key. The Portal never
/// stores it.
/// </summary>
/// <param name="PrivateKey">
/// The private half of a pair minted by the platform, or null when the team supplied its own public key.
/// </param>
/// <param name="KeyId">The key that <paramref name="PrivateKey"/> is the private half of.</param>
public sealed record IssuedCredential(Guid Id, string ClientId, string? PrivateKey, string? KeyId);
