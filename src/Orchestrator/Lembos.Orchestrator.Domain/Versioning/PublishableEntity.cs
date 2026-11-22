using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Versioning;

/// <summary>
/// The logical half of a versioned building block: a stable, named, owned entity that accumulates immutable
/// <see cref="VersionEntity"/>s, published, deprecated and withdrawn as ADR004 decides.
/// </summary>
/// <remarks>
/// Status changes go through this root rather than the version, because the root keeps version tags unique across the
/// set. This base raises no events. Subclasses raise their own from <see cref="OnVersionPublished"/> and
/// <see cref="OnVersionStatusChanged"/>.
/// <para>
/// It has the members of <see cref="OwnedEntity{TCreator,TOwner}"/> without deriving from it: a class has one base, and
/// the numbering underneath (<see cref="VersionedEntity{TCreator,TVersion}"/>) is shared with entities that are not
/// owned.
/// </para>
/// </remarks>
public abstract class PublishableEntity<TCreator, TOwner, TVersion> : VersionedEntity<TCreator, TVersion>, IOwnedEntity<TOwner>
    where TCreator : Entity
    where TOwner : Entity
    where TVersion : VersionEntity
{
    public Guid OwnerId { get; protected set; }
    public virtual TOwner? Owner { get; protected set; }

    // EF Core
    protected PublishableEntity() { }

    protected PublishableEntity(Guid ownerId, Guid? createdById)
        : base(createdById)
    {
        if (ownerId == Guid.Empty)
            throw new OrchestratorDomainException("Owner is required.");

        OwnerId = ownerId;
    }

    public void ChangeOwner(Guid newOwnerId, Guid? modifiedByUserId)
    {
        if (newOwnerId == Guid.Empty)
            throw new OrchestratorDomainException("Owner cannot be empty.");

        var oldOwnerId = OwnerId;
        OwnerId = newOwnerId;
        Touch(modifiedByUserId);
        OnOwnerChanged(oldOwnerId, newOwnerId);
    }

    /// <summary>
    /// The version a new instance pins by default: the most recently published one. Deprecated versions are left out.
    /// </summary>
    public TVersion? LatestPublished => Versions
        .Where(version => version.IsPreferred)
        .OrderByDescending(version => version.PublishedAt)
        .ThenByDescending(version => version.Sequence)
        .FirstOrDefault();

    public TVersion? FindVersion(string versionTag) =>
        Versions.FirstOrDefault(version =>
            string.Equals(version.VersionTag, versionTag, StringComparison.OrdinalIgnoreCase));

    // ── Versions ──

    /// <summary>
    /// Adds a version the subclass has constructed, and publishes it in the same step when
    /// <paramref name="publishImmediately"/> is true.
    /// </summary>
    protected TVersion AddVersion(TVersion version, bool publishImmediately, Guid? actingUserId)
    {
        ArgumentNullException.ThrowIfNull(version);

        if (FindVersion(version.VersionTag) is not null)
            throw new OrchestratorDomainException(
                $"Version '{version.VersionTag}' already exists on '{DescribeSelf()}'.");

        AddVersion(version, actingUserId, beforeAdding: added =>
        {
            if (!publishImmediately)
                return;

            EnsureVersionPublishable(added);
            added.Publish(actingUserId);
        });

        if (version.Status == VersionStatus.Published)
            OnVersionPublished(version);

        return version;
    }

    public void PublishVersion(Guid versionId, Guid? modifiedByUserId)
    {
        var version = RequireVersion(versionId);
        var previous = version.Status;

        EnsureVersionPublishable(version);
        version.Publish(modifiedByUserId);
        Touch(modifiedByUserId);

        OnVersionPublished(version);
        OnVersionStatusChanged(version, previous);
    }

    public void DeprecateVersion(Guid versionId, string reason, Guid? modifiedByUserId)
    {
        var version = RequireVersion(versionId);
        var previous = version.Status;

        version.Deprecate(reason);
        Touch(modifiedByUserId);

        OnVersionStatusChanged(version, previous);
    }

    public void WithdrawVersion(Guid versionId, string reason, Guid? modifiedByUserId)
    {
        var version = RequireVersion(versionId);
        var previous = version.Status;

        version.Withdraw(reason);
        Touch(modifiedByUserId);

        OnVersionStatusChanged(version, previous);
    }

    public void ReactivateVersion(Guid versionId, Guid? modifiedByUserId)
    {
        var version = RequireVersion(versionId);
        var previous = version.Status;

        version.Reactivate();
        Touch(modifiedByUserId);

        OnVersionStatusChanged(version, previous);
    }

    /// <summary>
    /// Renames a draft. The tag stays unique within this entity whatever the other versions' status, the same rule
    /// that <see cref="AddVersion(TVersion, bool, Guid?)"/> applies to a new version.
    /// </summary>
    protected TVersion RenameDraft(Guid versionId, string versionTag, Guid? modifiedByUserId)
    {
        var version = RequireVersion(versionId);

        if (FindVersion(versionTag.Trim()) is { } holder && holder.Id != versionId)
        {
            throw new OrchestratorDomainException(
                $"Version '{versionTag.Trim()}' already exists on '{DescribeSelf()}'.");
        }

        version.ChangeTag(versionTag);
        Touch(modifiedByUserId);
        return version;
    }

    /// <summary>
    /// Removes a version that is still a draft, freeing its <see cref="VersionEntity.VersionTag"/> for reuse.
    /// </summary>
    /// <remarks>
    /// Drafts only: nothing can have pinned a draft. A published version is taken out of service with
    /// <see cref="WithdrawVersion"/>. A draft is removed rather than withdrawn, because
    /// <see cref="AddVersion(TVersion, bool, Guid?)"/> refuses a duplicate tag whatever the existing version's status.
    /// A withdrawn draft would keep its tag forever.
    /// </remarks>
    protected void RemoveDraft(Guid versionId, Guid? modifiedByUserId)
    {
        var version = RequireVersion(versionId);

        if (version.Status != VersionStatus.Draft)
        {
            throw new OrchestratorDomainException(
                $"Version '{version.VersionTag}' is {version.Status.ToString().ToLowerInvariant()} " +
                "and cannot be discarded. Only a draft can be — anything published may already be " +
                "pinned, so it is withdrawn rather than removed.");
        }

        RemoveVersion(version, modifiedByUserId);
    }

    /// <summary>
    /// Deprecates every published version. A subclass calls it when the logical entity itself is retired, so no
    /// version of it still looks like a recommended choice.
    /// </summary>
    protected void DeprecateAllPublishedVersions(string reason)
    {
        foreach (var version in Versions.Where(version => version.Status == VersionStatus.Published).ToList())
        {
            var previous = version.Status;
            version.Deprecate(reason);
            OnVersionStatusChanged(version, previous);
        }
    }

    // ── Hooks ──

    protected virtual void OnOwnerChanged(Guid oldOwnerId, Guid newOwnerId) { }

    protected virtual void OnVersionPublished(TVersion version) { }

    protected virtual void OnVersionStatusChanged(TVersion version, VersionStatus previousStatus) { }

    /// <summary>
    /// Override to refuse publishing one version for its content. Throw from the override; returning allows it.
    /// </summary>
    /// <remarks>
    /// It runs at publish rather than at construction, because a draft is work in progress. Reactivating a deprecated
    /// version does not run it again: the content cannot have changed since it passed.
    /// </remarks>
    protected virtual void EnsureVersionPublishable(TVersion version) { }
}
