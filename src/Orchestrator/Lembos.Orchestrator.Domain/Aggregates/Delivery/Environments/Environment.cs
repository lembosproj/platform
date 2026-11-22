using Lembos.Core.Delivery;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// Where work is delivered: dev, staging, a PR preview, production. Its immutable <see cref="EnvironmentVersion"/>s
/// declare what it is.
/// </summary>
/// <remarks>
/// The root holds identity. Everything that can be decided lives on a version, so a change has an author, a diff and
/// an audit entry, and causes drift that a reconciler acts on. <see cref="EnvironmentStage"/> is a closed value object
/// because governance policies and placement rules match on it: a guardrail scoped to production has to match every
/// production environment, whatever its creator typed.
/// </remarks>
public class Environment : PublishableEntity<Principal, Group, EnvironmentVersion>, IAggregateRoot, IHasQualifiedName, IArchivable
{
    public QualifiedName Name { get; private set; } = null!;

    public EnvironmentType Type { get; private set; }
    public EnvironmentStage Stage { get; private set; } = null!;

    public string? Description { get; private set; }
    public EnvironmentStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == EnvironmentStatus.Archived;

    public string? ArchiveReason { get; private set; }
    public DateTimeOffset? ArchivedAt { get; private set; }

    // EF Core
    protected Environment() { }

    public Environment(
        QualifiedName name,
        EnvironmentType type,
        EnvironmentStage stage,
        Guid ownerId,
        string? description,
        Guid? createdById)
        : base(ownerId, createdById)
    {
        if (name is null)
            throw new OrchestratorDomainException("Environment name is required.");
        if (!Enum.IsDefined(type))
            throw new OrchestratorDomainException($"Invalid environment type '{type}'.");
        if (stage is null)
            throw new OrchestratorDomainException("Environment stage is required.");

        Id = Guid.CreateVersion7();
        Name = name;
        Type = type;
        Stage = stage;
        Description = description;
        Status = EnvironmentStatus.Active;

        RaiseDomainEvent(new EnvironmentCreatedDomainEvent(
            Id, name.ToString(), stage.Value, type.ToString()));
    }

    public EntityRef ToRef() => EntityRef.To(DeliveryEntityTypes.Environment, Id);

    /// <summary>
    /// The version a new realisation should pin. It is null until a version is published, and while the environment is
    /// archived.
    /// </summary>
    public EnvironmentVersion? EffectiveVersion =>
        Status == EnvironmentStatus.Active ? LatestPublished : null;

    /// <summary>The slots of the effective version. Empty while there is none.</summary>
    public IReadOnlyList<SlotDefinition> Slots => EffectiveVersion?.Slots ?? [];

    // ── Versions ──

    public EnvironmentVersion PublishNewVersion(
        string versionTag,
        EntityRef blueprintVersionRef,
        IEnumerable<EnvironmentTarget> targets,
        IEnumerable<string>? requiredCapabilities,
        bool allowsCrossTargetSlots,
        IEnumerable<SlotDefinition>? slots,
        IEnumerable<EnvironmentOutput>? declaredOutputs,
        IEnumerable<InputValue>? inputValues,
        string? description,
        Guid? publishedByUserId)
    {
        var version = BuildVersion(
            versionTag, blueprintVersionRef, targets, requiredCapabilities,
            allowsCrossTargetSlots, slots, declaredOutputs, inputValues, description,
            publishedByUserId);

        return AddVersion(version, publishImmediately: true, actingUserId: publishedByUserId);
    }

    /// <summary>
    /// Adds a version as a draft, so it can be reviewed and checked against the blueprints that would run here before
    /// anything realises it.
    /// </summary>
    public EnvironmentVersion DraftNewVersion(
        string versionTag,
        EntityRef blueprintVersionRef,
        IEnumerable<EnvironmentTarget> targets,
        IEnumerable<string>? requiredCapabilities,
        bool allowsCrossTargetSlots,
        IEnumerable<SlotDefinition>? slots,
        IEnumerable<EnvironmentOutput>? declaredOutputs,
        IEnumerable<InputValue>? inputValues,
        string? description,
        Guid? createdByUserId)
    {
        var version = BuildVersion(
            versionTag, blueprintVersionRef, targets, requiredCapabilities,
            allowsCrossTargetSlots, slots, declaredOutputs, inputValues, description,
            createdByUserId);

        return AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
    }

    /// <summary>Removes a draft version outright, which frees its tag.</summary>
    /// <remarks>
    /// <c>RemoveDraft</c> refuses anything but a draft. Withdrawing a draft instead would keep its tag reserved
    /// forever.
    /// </remarks>
    public void DiscardDraftVersion(Guid versionId, Guid? modifiedByUserId)
    {
        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException(
                $"Version '{versionId}' not found on environment '{Name}'.");

        var tag = version.VersionTag;

        RemoveDraft(versionId, modifiedByUserId);

        RaiseDomainEvent(new EnvironmentVersionDiscardedDomainEvent(Id, versionId, tag));
    }

    // ── A draft, section by section (ADR017) ──

    /// <summary>
    /// Starts a draft built from <paramref name="blueprintVersionRef"/> on <paramref name="target"/>. It is empty, or
    /// holds everything that <paramref name="copyFromVersionId"/> declares. The tag is never copied: a duplicate tag is
    /// refused, so a copied tag would fail for a reason unrelated to what the author changes.
    /// </summary>
    public EnvironmentVersion StartDraftVersion(
        string versionTag,
        EntityRef blueprintVersionRef,
        EnvironmentTarget target,
        Guid? copyFromVersionId,
        string? description,
        Guid? createdByUserId)
    {
        var seed = copyFromVersionId is { } seedId
            ? FindVersion(seedId) ?? throw new OrchestratorDomainException(
                $"Version '{seedId}' is not a version of environment '{Name}'.")
            : null;

        var version = new EnvironmentVersion(
            Id, versionTag?.Trim() ?? string.Empty, blueprintVersionRef, [target], null, false, null, null, null,
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(), createdByUserId);

        if (seed is not null)
        {
            version.CopyContentFrom(seed);

            // The target chosen in place of the seed's under its key — with the seed's others and its slots checked
            // against it.
            version.SetTarget(version.Targets.Any(existing => existing.Key == target.Key) ? target.Key : null, target);

            // The blueprint version chosen, not the seed's: what the author picked is what the values are read against.
            version.SetBlueprintVersion(blueprintVersionRef);
        }

        return AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
    }

    public EnvironmentVersion RenameDraftVersion(Guid versionId, string versionTag, Guid? modifiedByUserId)
    {
        var version = RenameDraft(versionId, versionTag, modifiedByUserId);
        Amended(version);
        return version;
    }

    public EnvironmentVersion UpdateDraftNotes(Guid versionId, string? description, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version =>
        {
            // Notes are not content — they describe a published version as well — but a draft's are what this edits.
            if (version.Status != VersionStatus.Draft)
                throw new OrchestratorDomainException($"Version '{version.VersionTag}' is no longer a draft.");

            version.UpdateDescription(string.IsNullOrWhiteSpace(description) ? null : description.Trim());
        });

    public EnvironmentVersion SetDraftBlueprintVersion(Guid versionId, EntityRef blueprintVersionRef, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetBlueprintVersion(blueprintVersionRef));

    public EnvironmentVersion SetDraftHosting(
        Guid versionId,
        IEnumerable<string>? requiredCapabilities,
        bool allowsCrossTargetSlots,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId,
            version => version.SetHosting(requiredCapabilities, allowsCrossTargetSlots));

    /// <summary>Names a target on a draft, or replaces the one under <paramref name="replacing"/> (ADR011).</summary>
    public EnvironmentVersion SetDraftTarget(
        Guid versionId,
        TargetKey? replacing,
        EnvironmentTarget target,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetTarget(replacing, target));

    public EnvironmentVersion RemoveDraftTarget(Guid versionId, TargetKey key, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.RemoveTarget(key));

    /// <summary>Replaces a draft's whole slot order: the slots that each slot depends on (ADR005).</summary>
    public EnvironmentVersion SetDraftSlotOrder(
        Guid versionId,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dependsOn,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetSlotOrder(dependsOn));

    /// <summary>Adds a slot, or replaces the one named <paramref name="replacing"/>.</summary>
    public EnvironmentVersion SetDraftSlot(
        Guid versionId,
        string? replacing,
        SlotDefinition slot,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetSlot(replacing, slot));

    public EnvironmentVersion RemoveDraftSlot(Guid versionId, string name, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.RemoveSlot(name));

    public EnvironmentVersion SetDraftOutput(Guid versionId, EnvironmentOutput output, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetDeclaredOutput(output));

    public EnvironmentVersion RemoveDraftOutput(Guid versionId, string name, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.RemoveDeclaredOutput(name));

    public EnvironmentVersion SetDraftInputValue(Guid versionId, InputValue value, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetInputValue(value));

    /// <summary>
    /// Replaces everything a draft supplies for one input, the input and each of its parts, with
    /// <paramref name="values"/>.
    /// </summary>
    public EnvironmentVersion SetDraftInput(Guid versionId, string input, IEnumerable<InputValue> values, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.ReplaceInput(input, values));

    public EnvironmentVersion ClearDraftInputValue(Guid versionId, string name, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.ClearInputValue(name));

    /// <summary>
    /// Applies one section's change through the root, so the concurrency token is bumped and the amendment event is
    /// raised. Audit and drift both listen for that event.
    /// </summary>
    private EnvironmentVersion Amend(Guid versionId, Guid? modifiedByUserId, Action<EnvironmentVersion> change)
    {
        // An archived environment is not an environment anybody may deploy into; reshaping a draft for it is work
        // on a promise nobody intends to keep.
        EnsureAcceptingNewVersions();

        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException($"Version '{versionId}' not found on environment '{Name}'.");

        // What a reader of the draft can tell apart. An edit that changes none of it — the same blueprint version or
        // notes saved again — is no amendment, and recording one would put a change nobody made in the audit trail.
        var before = (version.ContentHash, version.VersionTag, version.Description);

        change(version);

        if (before == (version.ContentHash, version.VersionTag, version.Description))
            return version;

        Touch(modifiedByUserId);
        Amended(version);
        return version;
    }

    private void Amended(EnvironmentVersion version) =>
        RaiseDomainEvent(new EnvironmentVersionAmendedDomainEvent(Id, version.Id, version.VersionTag, version.ContentHash));

    // ── Metadata ──

    public void Rename(QualifiedName newName, Guid? modifiedByUserId)
    {
        if (newName is null)
            throw new OrchestratorDomainException("Environment name is required.");
        if (Name == newName)
            return;

        var oldName = Name;
        Name = newName;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new EnvironmentRenamedDomainEvent(Id, oldName.ToString(), newName.ToString()));
    }

    public void UpdateDescription(string? description, Guid? modifiedByUserId)
    {
        if (Description == description)
            return;

        Description = description;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new EnvironmentDescriptionChangedDomainEvent(Id, Name.ToString()));
    }

    // ── Lifecycle ──

    /// <summary>Refuses new versions and new realisations, and leaves the instances that already run alone.</summary>
    public void Archive(string reason, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("An archive reason is required.");
        if (Status == EnvironmentStatus.Archived)
            throw new OrchestratorDomainException($"Environment '{Name}' is already archived.");

        Status = EnvironmentStatus.Archived;
        ArchiveReason = reason;
        ArchivedAt = DateTimeOffset.UtcNow;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentArchivedDomainEvent(Id, Name.ToString(), Stage.Value, reason));
    }

    public void Restore(Guid? modifiedByUserId)
    {
        if (Status != EnvironmentStatus.Archived)
            throw new OrchestratorDomainException($"Environment '{Name}' is not archived.");

        Status = EnvironmentStatus.Active;
        ArchiveReason = null;
        ArchivedAt = null;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentRestoredDomainEvent(Id, Name.ToString()));
    }

    // ── Release freeze ──

    /// <summary>When releases into this environment were frozen; null while they may enter.</summary>
    /// <remarks>
    /// A freeze is operational state, not a version, because it declares nothing about what the environment is made of
    /// (ADR015). Work that is already deploying here finishes.
    /// </remarks>
    public DateTimeOffset? ReleasesFrozenAt { get; private set; }

    public Guid? ReleasesFrozenByUserId { get; private set; }

    /// <summary>
    /// Why releases are frozen, in the words of the person who froze them. A waiting release shows it.
    /// </summary>
    public string? ReleaseFreezeReason { get; private set; }

    public bool ReleasesFrozen => ReleasesFrozenAt is not null;

    public void FreezeReleases(string reason, Guid? frozenByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("Say why releases are frozen — whoever lifts it needs to know.");

        if (ReleasesFrozen)
            return;

        ReleasesFrozenAt = DateTimeOffset.UtcNow;
        ReleasesFrozenByUserId = frozenByUserId;
        ReleaseFreezeReason = reason.Trim();
        Touch(frozenByUserId);

        RaiseDomainEvent(new EnvironmentReleasesFrozenDomainEvent(Id, Name.ToString(), ReleaseFreezeReason));
    }

    /// <summary>Lets releases enter again. Releases that wait on the freeze go on.</summary>
    public void UnfreezeReleases(Guid? modifiedByUserId)
    {
        if (!ReleasesFrozen)
            return;

        ReleasesFrozenAt = null;
        ReleasesFrozenByUserId = null;
        ReleaseFreezeReason = null;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentReleasesUnfrozenDomainEvent(Id, Name.ToString()));
    }

    // ── Versioning hooks ──

    /// <summary>
    /// The event is dispatched: a new version changes what every realisation should be, and which slots should exist.
    /// </summary>
    protected override void OnVersionPublished(EnvironmentVersion version) =>
        RaiseDomainEvent(new EnvironmentVersionPublishedDomainEvent(
            Id, Name.ToString(), version.Id, version.VersionTag,
            version.BlueprintVersionRef.Id,
            [.. version.Slots.Select(slot => slot.Name)]));

    protected override void OnVersionStatusChanged(
        EnvironmentVersion version,
        VersionStatus previousStatus) =>
        RaiseDomainEvent(new EnvironmentVersionStatusChangedDomainEvent(
            Id, version.Id, version.VersionTag,
            previousStatus.ToString(), version.Status.ToString(), version.StatusReason));

    /// <remarks>
    /// Checks only what <see cref="ReadinessOf"/> finds. Whether a dropped slot has drained is a question about other
    /// aggregates, so the application layer answers it before publishing.
    /// </remarks>
    protected override void EnsureVersionPublishable(EnvironmentVersion version) =>
        ReadinessOf(version).EnsurePublishable(Describe(version));

    /// <summary>How a refusal names a version.</summary>
    public string Describe(EnvironmentVersion version) => $"Version '{version.VersionTag}' of environment '{Name}'";

    /// <summary>
    /// What this aggregate alone can say about whether a draft can be published. A draft may declare the default slot
    /// beside named slots only to subdivide an environment whose version in force has the default slot.
    /// </summary>
    /// <remarks>
    /// The checks that need other aggregates are added under the same sections by the caller that reads them
    /// (<see cref="DraftReadiness.With"/>).
    /// </remarks>
    public DraftReadiness ReadinessOf(EnvironmentVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        if (LatestPublished is { } current && current.Id == version.Id)
            return new DraftReadiness([]);

        var subdividing = version.Slots.Count > 1
                          && version.Slots.Any(slot => slot.IsDefault)
                          && LatestPublished?.Slots.Any(slot => slot.IsDefault) != true;

        return new DraftReadiness(subdividing
            ?
            [
                new ReadinessItem(EnvironmentSections.Slots, ReadinessState.Blocked,
                    $"It declares named slots beside '{SlotDefinition.DefaultSlotName}', which the version in force "
                    + "does not have. The default slot exists only for an environment that is not subdivided; it stays "
                    + "beside named slots only while an environment that had it is subdivided.")
            ]
            : []);
    }

    protected override void EnsureAcceptingNewVersions()
    {
        if (Status == EnvironmentStatus.Archived)
            throw new OrchestratorDomainException(
                $"Environment '{Name}' is archived and accepts no new versions.");
    }

    protected override string DescribeSelf() => $"environment '{Name}'";

    private EnvironmentVersion BuildVersion(
        string versionTag,
        EntityRef blueprintVersionRef,
        IEnumerable<EnvironmentTarget> targets,
        IEnumerable<string>? requiredCapabilities,
        bool allowsCrossTargetSlots,
        IEnumerable<SlotDefinition>? slots,
        IEnumerable<EnvironmentOutput>? declaredOutputs,
        IEnumerable<InputValue>? inputValues,
        string? description,
        Guid? actingUserId)
    {
        return new EnvironmentVersion(
            Id, versionTag, blueprintVersionRef, targets, requiredCapabilities,
            allowsCrossTargetSlots, slots, declaredOutputs, inputValues, description,
            actingUserId);
    }
}
