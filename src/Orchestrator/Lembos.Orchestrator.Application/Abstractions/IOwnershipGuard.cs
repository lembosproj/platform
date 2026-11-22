using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Abstractions;

/// <summary>
/// The second authorization layer: does the current principal <em>reach</em> this particular entity?
/// </summary>
/// <remarks>
/// Handlers call this after they load the aggregate, so the owner group is already known and no extra read is needed.
/// That is why it is not a pipeline behavior. A behavior would have to load the entity by id before the handler does.
/// That doubles the reads of every mutation, to answer a question that the handler can answer at no cost.
/// </remarks>
public interface IOwnershipGuard
{
    /// <summary>
    /// Throws <see cref="Exceptions.ForbiddenException"/> unless the principal belongs to the owning
    /// group or one of its ancestors. Authority inherits downward, so a member of a parent group
    /// reaches everything its children own.
    /// </summary>
    /// <param name="entityDescription">
    /// How to name the entity if access is refused. A qualified name is much clearer in a 403 than a bare id, and this
    /// is the only place that still has the name.
    /// </param>
    ValueTask EnsureReachesAsync(
        Guid ownerGroupId,
        string entityDescription,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="EnsureReachesAsync(Guid, string, CancellationToken)"/> for an entity that the handler knows only by
    /// reference, such as a spec's subject or an instance's environment. A refusal names the entity by what the
    /// reference points at.
    /// </summary>
    /// <param name="describe">
    /// Wraps the resolved name, for example <c>name =&gt; $"{name}/{slot}"</c>. Null uses the name alone.
    /// </param>
    ValueTask EnsureReachesAsync(
        Guid ownerGroupId,
        EntityRef entity,
        Func<string, string>? describe = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the principal reaches the owner, without refusing. A read uses it to say which of its rows the reader
    /// may act on, so that a page offers only what the command would accept.
    /// </summary>
    ValueTask<bool> ReachesAsync(Guid ownerGroupId, CancellationToken cancellationToken = default);
}
