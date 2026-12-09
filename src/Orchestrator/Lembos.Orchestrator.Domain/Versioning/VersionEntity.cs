using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Versioning;

/// <summary>
/// One version of a versioned building block: an immutable snapshot of content, identified by a
/// <see cref="VersionTag"/> that is unique within its owning <see cref="PublishableEntity{TCreator,TOwner,TVersion}"/>.
/// </summary>
/// <remarks>
/// Content can change only while <see cref="VersionStatus.Draft"/>. Observations about a published version stay
/// writable (ADR004). <see cref="PublishedById"/> is a bare id with no navigation property, so this type does not
/// reach the Organization module's <c>Principal</c>. A subclass that wants the navigation adds it itself.
/// </remarks>
public abstract class VersionEntity : Entity, IVersion
{
    public Guid OwnerEntityId { get; protected set; }

    /// <summary>
    /// A string rather than a number: blueprints version as <c>1.7.5</c>, configurations as <c>7</c>, and forcing one
    /// into the other's scheme loses meaning.
    /// </summary>
    public string VersionTag { get; protected set; } = null!;

    public VersionStatus Status { get; protected set; }

    /// <summary>Set when the content is finalized. Two versions with the same hash carry the same content.</summary>
    public string? ContentHash { get; protected set; }

    public string? Description { get; protected set; }

    public DateTimeOffset CreatedAt { get; protected set; }
    public Guid? CreatedById { get; protected set; }
    public DateTimeOffset? PublishedAt { get; protected set; }
    public Guid? PublishedById { get; protected set; }

    /// <remarks>
    /// The tie-break for the latest version. Two versions published in one timer tick have the same
    /// <see cref="PublishedAt"/>, and ordering by it alone would pick the oldest. The id cannot break the tie:
    /// <see cref="Guid.CreateVersion7()"/> orders two ids made in one millisecond at random. Per owner, because versions
    /// are only compared with their siblings.
    /// </remarks>
    public int Sequence { get; protected set; }

    public string? DeprecationReason { get; protected set; }
    public string? WithdrawalReason { get; protected set; }

    /// <summary>The reason given when the version was deprecated or withdrawn. Null in any other status.</summary>
    public string? StatusReason => Status switch
    {
        VersionStatus.Deprecated => DeprecationReason,
        VersionStatus.Withdrawn => WithdrawalReason,
        _ => null
    };

    // EF Core
    protected VersionEntity() { }

    protected VersionEntity(
        Guid ownerEntityId,
        string versionTag,
        string? contentHash,
        string? description,
        Guid? createdById)
    {
        if (ownerEntityId == Guid.Empty)
            throw new OrchestratorDomainException("Owning entity is required for a version.");
        if (string.IsNullOrWhiteSpace(versionTag))
            throw new OrchestratorDomainException("Version tag is required.");

        Id = Guid.CreateVersion7();
        OwnerEntityId = ownerEntityId;
        VersionTag = versionTag;
        ContentHash = contentHash;
        Description = description;
        Status = VersionStatus.Draft;
        CreatedAt = DateTimeOffset.UtcNow;
        CreatedById = createdById;
    }

    void IVersion.AssignSequence(int sequence)
    {
        if (sequence < 1)
            throw new OrchestratorDomainException("A version sequence starts at 1.");

        Sequence = sequence;
    }

    /// <summary>
    /// True while a pin to this version still resolves. Deprecated counts, so anything already pinned to it keeps
    /// working. Whether something new should choose it is <see cref="IsPreferred"/>.
    /// </summary>
    public bool IsResolvable => Status is VersionStatus.Published or VersionStatus.Deprecated;

    public bool IsPreferred => Status == VersionStatus.Published;

    // ── Lifecycle ──

    public void Publish(Guid? publishedById)
    {
        if (Status != VersionStatus.Draft)
            throw new OrchestratorDomainException(
                $"Version '{VersionTag}' cannot be published from status {Status}.");

        Status = VersionStatus.Published;
        PublishedAt = DateTimeOffset.UtcNow;
        PublishedById = publishedById;
    }

    public void Deprecate(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A deprecation reason is required.");
        if (Status != VersionStatus.Published)
            throw new OrchestratorDomainException(
                $"Version '{VersionTag}' cannot be deprecated from status {Status}.");

        Status = VersionStatus.Deprecated;
        DeprecationReason = reason;
    }

    public void Withdraw(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A withdrawal reason is required.");
        if (Status == VersionStatus.Withdrawn)
            throw new OrchestratorDomainException($"Version '{VersionTag}' is already withdrawn.");

        Status = VersionStatus.Withdrawn;
        WithdrawalReason = reason;
    }

    /// <summary>
    /// Returns a deprecated or withdrawn version to <see cref="VersionStatus.Published"/>, never to Draft: the content
    /// may already be pinned, so it must not become editable again.
    /// </summary>
    public void Reactivate()
    {
        if (Status is not (VersionStatus.Deprecated or VersionStatus.Withdrawn))
            throw new OrchestratorDomainException(
                $"Version '{VersionTag}' cannot be reactivated from status {Status}.");

        Status = VersionStatus.Published;
        DeprecationReason = null;
        WithdrawalReason = null;
    }

    // ── Content ──

    /// <summary>
    /// Changes a draft's tag. Only a draft's tag changes: something may pin a published tag, and renaming it would
    /// change what the pin means.
    /// </summary>
    internal void ChangeTag(string versionTag)
    {
        EnsureContentMutable();

        if (string.IsNullOrWhiteSpace(versionTag))
            throw new OrchestratorDomainException("Version tag is required.");

        VersionTag = versionTag.Trim();
    }

    public void UpdateDescription(string? description)
    {
        Description = description;
    }

    /// <summary>Guard every content setter on a subclass with this.</summary>
    protected void EnsureContentMutable()
    {
        if (Status != VersionStatus.Draft)
            throw new OrchestratorDomainException(
                $"Version '{VersionTag}' is {Status} and its content can no longer change. " +
                "Publish a new version instead.");
    }

    protected void SetContentHash(string? contentHash)
    {
        EnsureContentMutable();
        ContentHash = contentHash;
    }
}
