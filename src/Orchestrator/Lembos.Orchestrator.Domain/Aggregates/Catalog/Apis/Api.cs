using Lembos.Core.Catalog;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;

/// <summary>An interface that Components provide or consume. It may exist without a software system.</summary>
public class Api : VersionedCatalogEntity<ApiSpecVersion>, IArchivable
{
    public override string EntityType => CatalogEntityTypes.Api;

    public ApiType Type { get; private set; }
    public LifecycleStage Lifecycle { get; private set; } = null!;
    public ApiStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == ApiStatus.Archived;
    public Guid? SoftwareSystemId { get; private set; }
    public virtual SoftwareSystems.SoftwareSystem? SoftwareSystem { get; private set; }

    /// <summary>
    /// The specification a consumer should read today. Null until a version is published, because an Api can be
    /// declared before its contract is written.
    /// </summary>
    public ApiSpecVersion? CurrentSpec => LatestPublished;

    // EF Core
    protected Api() { }

    public Api(
        QualifiedName name,
        Guid ownerId,
        ApiType type,
        LifecycleStage lifecycle,
        Guid? softwareSystemId,
        CatalogMetadata? metadata,
        Guid? createdById)
        : base(name, ownerId, metadata, createdById)
    {
        if (!Enum.IsDefined(type))
            throw new OrchestratorDomainException($"Invalid API type '{type}'.");
        if (lifecycle is null)
            throw new OrchestratorDomainException("API lifecycle is required.");

        Type = type;
        Lifecycle = lifecycle;
        SoftwareSystemId = softwareSystemId;
        Status = ApiStatus.Active;

        RaiseDomainEvent(new ApiCreatedDomainEvent(Id, name.ToString(), type.ToString(), lifecycle.Value, softwareSystemId));
    }

    // ── Specification versions ──

    public ApiSpecVersion PublishSpecVersion(
        string versionTag,
        string? content,
        string? contentType,
        string? url,
        string? description,
        Guid publishedByUserId)
    {
        RequireActor(publishedByUserId);

        var version = new ApiSpecVersion(
            Id, versionTag, content, contentType, url, description, publishedByUserId);

        return AddVersion(version, publishImmediately: true, actingUserId: publishedByUserId);
    }

    public ApiSpecVersion DraftSpecVersion(
        string versionTag,
        string? content,
        string? contentType,
        string? url,
        string? description,
        Guid createdByUserId)
    {
        RequireActor(createdByUserId);

        var version = new ApiSpecVersion(
            Id, versionTag, content, contentType, url, description, createdByUserId);

        return AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
    }

    // ── A draft, section by section (ADR017) ──

    /// <summary>
    /// Starts a draft that is empty or holds a copy of the document of <paramref name="copyFromVersionId"/>. The tag
    /// and notes are never copied: a duplicate tag is refused, so a copied tag would fail for a reason that has nothing
    /// to do with what the author changes.
    /// </summary>
    public ApiSpecVersion DraftSpecVersion(
        string versionTag,
        Guid? copyFromVersionId,
        string? description,
        Guid createdByUserId)
    {
        RequireActor(createdByUserId);

        var seed = copyFromVersionId is { } seedId
            ? FindVersion(seedId) ?? throw new OrchestratorDomainException(
                $"Version '{seedId}' is not a version of Api '{Name}'.")
            : null;

        var version = new ApiSpecVersion(
            Id, versionTag?.Trim() ?? string.Empty, string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            createdByUserId);

        if (seed is not null)
            version.CopyContentFrom(seed);

        return AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
    }

    /// <summary>
    /// Sets the inline body and the URL together, so a draft that had a URL and now gets a body loses the URL.
    /// </summary>
    public ApiSpecVersion SetDraftDocument(
        Guid versionId,
        string? content,
        string? contentType,
        string? url,
        Guid modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.UpdateContent(
            string.IsNullOrWhiteSpace(content) ? null : content,
            string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(contentType) ? null : contentType.Trim(),
            string.IsNullOrWhiteSpace(url) ? null : url.Trim()));

    public ApiSpecVersion SetDraftNotes(Guid versionId, string? description, Guid modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version =>
            version.UpdateDescription(string.IsNullOrWhiteSpace(description) ? null : description.Trim()));

    /// <summary>Only a draft's tag can change, because a consumer pins to a published tag.</summary>
    public ApiSpecVersion RenameDraftSpecVersion(Guid versionId, string versionTag, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        var version = RenameDraft(versionId, versionTag, modifiedByUserId);
        Amended(version);
        return version;
    }

    /// <summary>Deletes a draft outright and frees its tag. An abandoned design is not worth a permanent row.</summary>
    public void DiscardDraftSpecVersion(Guid versionId, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException($"Specification version '{versionId}' not found on Api '{Name}'.");

        var tag = version.VersionTag;

        RemoveDraft(versionId, modifiedByUserId);

        RaiseDomainEvent(new ApiSpecVersionDiscardedDomainEvent(Id, versionId, tag));
    }

    private ApiSpecVersion Amend(Guid versionId, Guid modifiedByUserId, Action<ApiSpecVersion> change)
    {
        RequireActor(modifiedByUserId);
        EnsureAcceptingNewVersions();

        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException($"Specification version '{versionId}' not found on Api '{Name}'.");

        // An edit that changes nothing a reader can tell apart is no amendment.
        var before = (version.ContentHash, version.ContentType, version.Description);

        change(version);

        if (before == (version.ContentHash, version.ContentType, version.Description))
            return version;

        Touch(modifiedByUserId);
        Amended(version);
        return version;
    }

    private void Amended(ApiSpecVersion version) =>
        RaiseDomainEvent(new ApiSpecVersionAmendedDomainEvent(Id, version.Id, version.VersionTag, version.ContentHash));

    // ── Readiness ──

    /// <summary>
    /// The status of each section of a draft. Publishing refuses from it, and the version page shows it (ADR017). The
    /// application adds the check that an inline document parses (<see cref="DraftReadiness.With"/>).
    /// </summary>
    public DraftReadiness ReadinessOf(ApiSpecVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return new DraftReadiness(
        [
            !version.HasDocument
                ? new ReadinessItem(ApiSections.Document, ReadinessStatus.Blocked,
                    "No document yet. Paste it, or link to where it lives.")
                : !string.IsNullOrWhiteSpace(version.Content)
                    ? new ReadinessItem(ApiSections.Document, ReadinessStatus.Ready,
                        $"Held inline{(version.ContentType is { } type ? $" as {type}" : string.Empty)}.")
                    : new ReadinessItem(ApiSections.Document, ReadinessStatus.Ready,
                        "Linked. Read from where it lives each time it is shown.")
        ]);
    }

    /// <summary>How a refusal message names a version.</summary>
    public string Describe(ApiSpecVersion version) => $"Version '{version.VersionTag}' of Api '{Name}'";

    // ── Mutations ──

    public void ChangeType(ApiType newType, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (!Enum.IsDefined(newType))
            throw new OrchestratorDomainException($"Invalid API type '{newType}'.");
        if (Type == newType)
            return;

        var oldType = Type;
        Type = newType;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ApiTypeChangedDomainEvent(Id, oldType.ToString(), newType.ToString()));
    }

    public void ChangeLifecycle(LifecycleStage newLifecycle, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (newLifecycle is null)
            throw new OrchestratorDomainException("Lifecycle cannot be empty.");
        if (Lifecycle == newLifecycle)
            return;

        var oldLifecycle = Lifecycle;
        Lifecycle = newLifecycle;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ApiLifecycleChangedDomainEvent(Id, oldLifecycle.Value, newLifecycle.Value));
    }

    public void ChangeSoftwareSystem(Guid? newSoftwareSystemId, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (SoftwareSystemId == newSoftwareSystemId)
            return;

        var oldSoftwareSystemId = SoftwareSystemId;
        SoftwareSystemId = newSoftwareSystemId;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ApiSoftwareSystemChangedDomainEvent(Id, oldSoftwareSystemId, newSoftwareSystemId));
    }

    public void Archive(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status == ApiStatus.Archived)
            throw new OrchestratorDomainException($"Api '{Name}' is already archived.");

        Status = ApiStatus.Archived;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityArchivedDomainEvent(Id, EntityType));
    }

    public void Restore(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status != ApiStatus.Archived)
            throw new OrchestratorDomainException($"Api '{Name}' is not archived.");

        Status = ApiStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityRestoredDomainEvent(Id, EntityType));
    }

    // ── Versioning hooks ──

    protected override void OnVersionPublished(ApiSpecVersion version) =>
        RaiseDomainEvent(new ApiSpecVersionPublishedDomainEvent(Id, version.Id, version.VersionTag));

    protected override void OnVersionStatusChanged(
        ApiSpecVersion version,
        VersionStatus previousStatus) =>
        RaiseDomainEvent(new ApiSpecVersionStatusChangedDomainEvent(
            Id, version.Id, version.VersionTag, previousStatus.ToString(), version.Status.ToString(), version.StatusReason));

    protected override void EnsureVersionPublishable(ApiSpecVersion version) =>
        ReadinessOf(version).EnsurePublishable(Describe(version));

    protected override void EnsureAcceptingNewVersions()
    {
        if (Status == ApiStatus.Archived)
            throw new OrchestratorDomainException(
                $"Api '{Name}' is archived and cannot accept new specification versions.");
    }
}
