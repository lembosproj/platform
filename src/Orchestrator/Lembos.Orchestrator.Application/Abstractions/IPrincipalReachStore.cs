namespace Lembos.Orchestrator.Application.Abstractions;

/// <summary>
/// How far a principal's ownership reach extends, in the only two forms the platform has: a set of groups to
/// intersect an owner's ancestor chain against, and the one bypass that skips the intersection entirely.
/// </summary>
/// <param name="IsUnbounded">
/// Reaches every owner, whatever <paramref name="GroupIds"/> holds. It is true for the platform's own seeded principal,
/// which belongs to no group and so has nothing to intersect. That is ADR006's single authorization bypass. It is also
/// true for a service account that was granted reach over the whole organisation. That account is checked the same
/// way, but its reach is a grant that an operator can revoke.
/// </param>
/// <param name="GroupIds">
/// The groups that reach is derived from. For a person, the groups they belong to. For a service account, the group
/// subtrees it has been <em>granted</em>. A machine is never a member of a group, so the two sets come from different
/// places and are then compared the same way.
/// </param>
/// <param name="PrincipalId">Whose reach this is, so a refusal can name them; null when there is no principal.</param>
public sealed record PrincipalReach(bool IsUnbounded, IReadOnlyCollection<Guid> GroupIds, Guid? PrincipalId = null)
{
    /// <summary>Reaches nothing owned — an unauthenticated request, or a principal that no longer exists.</summary>
    public static readonly PrincipalReach None = new(false, []);
}

/// <summary>
/// Reads a principal's reach from the Orchestrator's own tables.
/// </summary>
/// <remarks>
/// <b>It deliberately does not read a token claim.</b> Group membership is the Orchestrator's own data. A claim that
/// carries it is stale from the moment it is issued, grows with the number of groups a person belongs to, and gives one
/// fact two sources that can disagree.
/// <para>
/// It is one method, not a composition of the user and service-account read stores. Reach is a single question with
/// one answer per principal. Answering it by asking "is this a machine?" and then "what does it hold?" through the read
/// models of two aggregates would make the cost and correctness of the authorization path depend on two unrelated
/// projections.
/// </para>
/// </remarks>
public interface IPrincipalReachStore
{
    /// <summary>
    /// The principal's reach, or <see cref="PrincipalReach.None"/> when no such principal exists.
    /// </summary>
    /// <remarks>
    /// A missing principal is not an error here. A token can outlive the row it names, for example when an account is
    /// archived and deleted during a session. The correct answer to "what does it reach" is then nothing, and the
    /// ownership layer refuses the request in its own words.
    /// </remarks>
    Task<PrincipalReach> GetAsync(Guid principalId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Every reach a request must satisfy: the principal's own, and the actor's when a machine is acting for
/// them.
/// </summary>
/// <remarks>
/// It holds two reaches, not one merged set, because merging them would be wrong. Reach is not the group set itself. It
/// is the set intersected against an owner's <em>ancestor chain</em>. So a person in <c>engineering/payments</c> and an
/// agent granted <c>engineering</c> have no group in common, yet every entity the person reaches is also inside the
/// agent's grant. Intersecting the sets would refuse that delegation outright. The question ADR006 asks is whether both
/// reach the entity.
/// </remarks>
/// <param name="Principal">The principal the request is made for: the subject of the token.</param>
/// <param name="Actor">
/// The machine that performs the request, or null when the principal is acting directly. It is present only on a
/// delegated token. There ADR006 requires the resulting authority to be the intersection of both. An integration that
/// acts for an administrator must not reach everything the administrator reaches.
/// </param>
public sealed record RequestReach(PrincipalReach Principal, PrincipalReach? Actor)
{
    /// <summary>True when nothing constrains this request — every side of it reaches every owner.</summary>
    public bool IsUnbounded => Principal.IsUnbounded && Actor is null or { IsUnbounded: true };

    /// <summary>
    /// The reaches an entity has to satisfy. Every one of them, because delegation narrows and never widens.
    /// </summary>
    /// <remarks>
    /// An unbounded side is omitted rather than represented as an empty set, which would refuse everything.
    /// </remarks>
    public IEnumerable<PrincipalReach> Constraints
    {
        get
        {
            if (!Principal.IsUnbounded)
                yield return Principal;

            if (Actor is { IsUnbounded: false } actor)
                yield return actor;
        }
    }
}

/// <summary>
/// The reach behind the current request, resolved once and reused.
/// </summary>
/// <remarks>
/// It is separate from <see cref="IPrincipalReachStore"/> so that the per-request cache has a place to live. A handler
/// that guards three entities asks three times, and reach cannot change inside one request. Resolving reach on each
/// call would put three identical queries on the hot path of every mutation.
/// </remarks>
public interface ICurrentPrincipalReach
{
    ValueTask<RequestReach> ResolveAsync(CancellationToken cancellationToken = default);
}
