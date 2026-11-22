namespace Lembos.Orchestrator.Domain.Versioning;

/// <summary>
/// One of an entity's numbered versions: a building block's <see cref="VersionEntity"/>, or anything else an owner
/// keeps an ordered history of.
/// </summary>
/// <remarks>
/// Read-only outside the domain: only the owner holds the siblings, so only it can know the next number.
/// </remarks>
public interface IVersion
{
    Guid OwnerEntityId { get; }

    /// <summary>
    /// The position in the order its owner added versions: 1, 2, 3. The owner assigns it, and it is never reused.
    /// </summary>
    int Sequence { get; }

    DateTimeOffset CreatedAt { get; }

    Guid? CreatedById { get; }

    internal void AssignSequence(int sequence);
}
