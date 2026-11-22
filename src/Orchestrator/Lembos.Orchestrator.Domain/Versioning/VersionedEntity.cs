using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Versioning;

/// <summary>
/// An entity that keeps an ordered history of <typeparamref name="TVersion"/>s: it numbers each as it is added, finds
/// one by id or number, and says which is the latest.
/// </summary>
/// <remarks>
/// No lifecycle and no owner. <see cref="PublishableEntity{TCreator,TOwner,TVersion}"/> adds those (ADR004).
/// </remarks>
public abstract class VersionedEntity<TCreator, TVersion> : AuditableEntity<TCreator>
    where TCreator : Entity
    where TVersion : Entity, IVersion
{
    private readonly List<TVersion> _versions = [];
    public IReadOnlyCollection<TVersion> Versions => _versions.AsReadOnly();

    // EF Core
    protected VersionedEntity() { }

    protected VersionedEntity(Guid? createdById)
        : base(createdById)
    {
    }

    /// <summary>The version added last, whatever its status.</summary>
    public TVersion? LatestVersion => _versions.MaxBy(version => version.Sequence);

    public TVersion? FindVersion(Guid versionId) =>
        _versions.FirstOrDefault(version => version.Id == versionId);

    public TVersion? FindVersion(int sequence) =>
        _versions.FirstOrDefault(version => version.Sequence == sequence);

    /// <summary>
    /// Adds a version the subclass has constructed, numbering it after its siblings. <paramref name="beforeAdding"/>
    /// runs after this entity accepts the version and before it is numbered, so a step that can still refuse, such as
    /// a publish check, refuses before anything changes.
    /// </summary>
    protected TVersion AddVersion(TVersion version, Guid? actingUserId, Action<TVersion>? beforeAdding = null)
    {
        ArgumentNullException.ThrowIfNull(version);

        if (version.OwnerEntityId != Id)
            throw new OrchestratorDomainException(
                "Version belongs to a different entity and cannot be added here.");

        EnsureAcceptingNewVersions();
        beforeAdding?.Invoke(version);

        // Off the siblings rather than off a count, so removing one cannot hand a later version a number an earlier
        // one already holds.
        version.AssignSequence(_versions.Count == 0 ? 1 : _versions.Max(sibling => sibling.Sequence) + 1);

        _versions.Add(version);
        Touch(actingUserId);

        return version;
    }

    /// <summary>Takes a version out of the history. Its number is never reused.</summary>
    protected void RemoveVersion(TVersion version, Guid? modifiedByUserId)
    {
        _versions.Remove(version);
        Touch(modifiedByUserId);
    }

    /// <summary>
    /// Override to refuse new versions, for example once the entity is archived. Throw from the override; returning
    /// allows it.
    /// </summary>
    protected virtual void EnsureAcceptingNewVersions() { }

    /// <summary>How error messages name this entity. The id, unless a subclass has a name to show.</summary>
    protected virtual string DescribeSelf() => Id.ToString();

    protected TVersion RequireVersion(Guid versionId) =>
        FindVersion(versionId)
        ?? throw new OrchestratorDomainException($"Version '{versionId}' not found on '{DescribeSelf()}'.");
}
