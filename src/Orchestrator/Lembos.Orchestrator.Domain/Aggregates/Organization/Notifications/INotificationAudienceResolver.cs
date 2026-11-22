namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>
/// The people a notification may be addressed to: those whose groups reach its subject, nearest first (ADR019).
/// </summary>
/// <remarks>
/// Not an aggregate's reader. It only narrows, by group membership and by what roles grant. Whether a person could
/// approve a step is asked of <c>GroupExecution.CanBeApprovedBy</c> in memory, so that rule keeps its one definition.
/// </remarks>
public interface INotificationAudienceResolver
{
    /// <summary>
    /// The active members of a group and of each group above it, one level per group, the group itself first.
    /// </summary>
    Task<IReadOnlyList<IReadOnlyList<Addressee>>> GetMembersUpwardAsync(Guid groupId, CancellationToken ct = default);

    /// <summary>An active person, or null for a machine, an archived account or one not yet arrived.</summary>
    Task<Addressee?> GetPersonAsync(Guid principalId, CancellationToken ct = default);
}

/// <summary>A person a notification could be put to, with every permission their active roles grant.</summary>
public sealed record Addressee(Guid UserId, IReadOnlyCollection<string> Permissions);
