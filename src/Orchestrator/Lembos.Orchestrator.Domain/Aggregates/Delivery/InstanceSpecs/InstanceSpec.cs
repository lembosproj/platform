using Lembos.Core;
using Lembos.Core.Delivery;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// A Component's or Resource's developer-owned declaration of intent, with immutable versions. One per catalogue
/// entry, told apart by <see cref="InstanceSpecType"/>. The Group that owns the entry owns the spec, so a developer can
/// edit their spec and not the platform-owned <c>Environment</c> it lands in (see ADR006).
/// </summary>
public class InstanceSpec : PublishableEntity<Principal, Group, InstanceSpecVersion>, IAggregateRoot
{
    public InstanceSpecType Type { get; private set; }

    /// <summary>The Component or Resource this declares intent for.</summary>
    public EntityRef SubjectRef { get; private set; } = null!;

    // EF Core
    protected InstanceSpec() { }

    public InstanceSpec(InstanceSpecType type, EntityRef subjectRef, Guid ownerId, Guid? createdById)
        : base(ownerId, createdById)
    {
        if (!Enum.IsDefined(type))
            throw new OrchestratorDomainException($"Invalid instance spec type '{type}'.");
        if (subjectRef is null)
            throw new OrchestratorDomainException("A spec must reference what it declares intent for.");

        var expectedSubjectType = type == InstanceSpecType.Component
            ? CatalogEntityTypes.Component
            : CatalogEntityTypes.Resource;

        if (subjectRef.Type != expectedSubjectType)
        {
            throw new OrchestratorDomainException(
                $"{Article.CapitalBefore(type)} spec must reference a '{expectedSubjectType}', not '{subjectRef.Type}'.");
        }

        Id = Guid.CreateVersion7();
        Type = type;
        SubjectRef = subjectRef;

        RaiseDomainEvent(new InstanceSpecCreatedDomainEvent(Id, type.ToString(), subjectRef.Id));
    }

    public EntityRef ToRef() => EntityRef.To(InstanceSpecRefType, Id);

    public const string InstanceSpecRefType = "instance-spec";

    /// <summary>
    /// The version a new instance should pin. Null until a version is published: a catalogue entry can exist before
    /// anyone declares how it runs.
    /// </summary>
    public InstanceSpecVersion? EffectiveVersion => LatestPublished;

    // ── Versions ──

    public InstanceSpecVersion PublishNewVersion(
        string versionTag,
        EntityRef blueprintVersionRef,
        string? description,
        Guid? publishedByUserId,
        IEnumerable<InputValue>? inputValues = null,
        PlacementIntent? intent = null,
        RetentionPolicy? retention = null,
        ReleaseGraph? releaseGraph = null)
    {
        var version = new InstanceSpecVersion(
            Id, Type, versionTag, blueprintVersionRef, description, publishedByUserId,
            inputValues, intent, retention, releaseGraph);

        return AddVersion(version, publishImmediately: true, actingUserId: publishedByUserId);
    }

    public InstanceSpecVersion DraftNewVersion(
        string versionTag,
        EntityRef blueprintVersionRef,
        string? description,
        Guid? createdByUserId,
        IEnumerable<InputValue>? inputValues = null,
        PlacementIntent? intent = null,
        RetentionPolicy? retention = null,
        ReleaseGraph? releaseGraph = null)
    {
        var version = new InstanceSpecVersion(
            Id, Type, versionTag, blueprintVersionRef, description, createdByUserId,
            inputValues, intent, retention, releaseGraph);

        return AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
    }

    // ── A draft, section by section (ADR017) ──

    /// <summary>
    /// Starts a draft written against <paramref name="builtAgainst"/>. It is empty, or holds everything
    /// <paramref name="copyFromVersionId"/> declares. The blueprint version is asked for here, so no version is ever
    /// without the schema its values are read and checked against. The tag is never copied, because a duplicate tag is
    /// refused.
    /// </summary>
    public InstanceSpecVersion StartDraftVersion(
        string versionTag,
        EntityRef builtAgainst,
        Guid? copyFromVersionId,
        string? description,
        Guid? createdByUserId)
    {
        var seed = copyFromVersionId is { } seedId
            ? FindVersion(seedId) ?? throw new OrchestratorDomainException(
                $"Version '{seedId}' is not a version of this spec.")
            : null;

        var version = new InstanceSpecVersion(
            Id, Type, versionTag?.Trim() ?? string.Empty, builtAgainst,
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(), createdByUserId,
            retention: seed?.Retention?.Copy());

        if (seed is not null)
            version.CopyContentFrom(Type, seed);

        // The schema chosen, not the seed's: what the author picked is what the values are read against.
        version.UpdateBlueprintVersionRef(builtAgainst);

        return AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
    }

    /// <summary>
    /// Sets the blueprint version a draft runs and is written against. The draft keeps its values as written. The
    /// inputs section reports a value the new blueprint version does not accept, so switching back loses nothing.
    /// </summary>
    public InstanceSpecVersion SetDraftBlueprint(Guid versionId, EntityRef blueprintVersionRef, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.UpdateBlueprintVersionRef(blueprintVersionRef));

    /// <summary>
    /// Sets where a draft asks to run and the path a release walks through those environments. An environment keeps
    /// its overrides and rules while it stays in the placement, and a slot keeps its own while the slot stays. An
    /// environment or slot that leaves loses them.
    /// </summary>
    /// <param name="placement">
    /// Each environment, its slots, and its rounds (null for the environment's own order). Null or empty asks to run
    /// nowhere.
    /// </param>
    public InstanceSpecVersion SetDraftDelivery(
        Guid versionId,
        IReadOnlyList<(EntityRef Environment, IReadOnlyList<string> Slots, IReadOnlyList<IReadOnlyList<string>>? Rounds)>? placement,
        ReleaseGraph? releaseGraph,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version =>
        {
            version.UpdateIntent(placement is not { Count: > 0 }
                ? null
                : new PlacementIntent(placement.Select(entry =>
                {
                    var kept = version.Intent?.EntryFor(entry.Environment);
                    var slots = entry.Slots.Select(SlotDefinition.NormaliseName).ToHashSet(StringComparer.Ordinal);

                    return new PlacementIntentEntry(
                        entry.Environment,
                        entry.Slots,
                        kept?.InputOverrides.Select(value => value.Copy()),
                        kept?.SlotOverrides
                            .Where(pair => slots.Contains(pair.Key))
                            .ToDictionary(pair => pair.Key, pair => (IReadOnlyList<InputValue>)[.. pair.Value.Select(value => value.Copy())]),
                        kept?.HasEnvironmentLayer ?? false,
                        kept?.EnvironmentRules,
                        kept?.SlotRules.Where(pair => slots.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value),
                        entry.Rounds);
                })));
            version.UpdateReleaseGraph(releaseGraph);
        });

    /// <summary>
    /// Sets a draft's input values in layers: the version's own (Common), each environment's, and each slot's, with
    /// their <see cref="InputMergeRule"/>s. An override or rule for an environment or slot the placement does not name
    /// is refused, because nothing would read it. An environment or slot given an empty entry still has a layer; one
    /// left out has none.
    /// </summary>
    public InstanceSpecVersion SetDraftInputs(
        Guid versionId,
        IEnumerable<InputValue>? values,
        IReadOnlyDictionary<EntityRef, IReadOnlyList<InputValue>>? overrides,
        IReadOnlyDictionary<(EntityRef Environment, string Slot), IReadOnlyList<InputValue>>? slotOverrides,
        Guid? modifiedByUserId,
        IReadOnlyDictionary<EntityRef, IReadOnlyList<InputMergeRule>>? rules = null,
        IReadOnlyDictionary<(EntityRef Environment, string Slot), IReadOnlyList<InputMergeRule>>? slotRules = null) =>
        Amend(versionId, modifiedByUserId, version =>
        {
            var byEnvironment = overrides ?? new Dictionary<EntityRef, IReadOnlyList<InputValue>>();
            var bySlot = slotOverrides ?? new Dictionary<(EntityRef, string), IReadOnlyList<InputValue>>();
            var rulesByEnvironment = rules ?? new Dictionary<EntityRef, IReadOnlyList<InputMergeRule>>();
            var rulesBySlot = slotRules ?? new Dictionary<(EntityRef, string), IReadOnlyList<InputMergeRule>>();

            if (byEnvironment.Keys.Concat(bySlot.Keys.Select(key => key.Environment))
                    .Concat(rulesByEnvironment.Keys).Concat(rulesBySlot.Keys.Select(key => key.Environment))
                    .FirstOrDefault(environment => version.Intent?.EntryFor(environment) is null) is { } stray)
            {
                throw new OrchestratorDomainException(
                    $"Overrides for {stray}, which this version does not place in: they would never be read. "
                    + "Place it there first.");
            }

            version.ReplaceInputValues(values);

            if (version.Intent is { } intent)
            {
                version.UpdateIntent(new PlacementIntent(intent.Entries.Select(entry =>
                {
                    // Each layer keeps only what differs from what it would read (InputLayering.Differences): the
                    // environment's from Common, a slot's from its environment's layer over Common.
                    var (environmentValues, environmentRules) = InputLayering.Differences(
                        version.InputValues,
                        byEnvironment.GetValueOrDefault(entry.EnvironmentRef) ?? [],
                        rulesByEnvironment.GetValueOrDefault(entry.EnvironmentRef) ?? []);
                    var environmentReads = InputLayering.Over(version.InputValues, environmentValues, environmentRules);

                    var slots = bySlot.Where(pair => pair.Key.Environment == entry.EnvironmentRef).Select(pair => pair.Key.Slot)
                        .Concat(rulesBySlot.Where(pair => pair.Key.Environment == entry.EnvironmentRef).Select(pair => pair.Key.Slot))
                        .Distinct(StringComparer.Ordinal)
                        .Select(slot => (Slot: slot, Layer: InputLayering.Differences(
                            environmentReads,
                            bySlot.GetValueOrDefault((entry.EnvironmentRef, slot)) ?? [],
                            rulesBySlot.GetValueOrDefault((entry.EnvironmentRef, slot)) ?? [])))
                        .ToList();

                    return new PlacementIntentEntry(
                        entry.EnvironmentRef, entry.SlotNames,
                        environmentValues,
                        slots.ToDictionary(slot => slot.Slot, slot => slot.Layer.Values),
                        byEnvironment.ContainsKey(entry.EnvironmentRef) || rulesByEnvironment.ContainsKey(entry.EnvironmentRef),
                        environmentRules,
                        slots.ToDictionary(slot => slot.Slot, slot => slot.Layer.Rules),
                        entry.SlotRounds);
                })));
            }
        });

    public InstanceSpecVersion SetDraftRetention(Guid versionId, RetentionPolicy? retention, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.UpdateRetention(Type, retention));

    public InstanceSpecVersion SetDraftNotes(Guid versionId, string? description, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version =>
            version.UpdateDescription(string.IsNullOrWhiteSpace(description) ? null : description.Trim()));

    /// <summary>
    /// Corrects a draft's tag. Only a draft's tag changes, because a release names a published tag. A draft exists
    /// from its first sheet, so a mistyped tag must not mean discarding the draft.
    /// </summary>
    public InstanceSpecVersion RenameDraftVersion(Guid versionId, string versionTag, Guid? modifiedByUserId)
    {
        var version = RenameDraft(versionId, versionTag, modifiedByUserId);
        Amended(version);
        return version;
    }

    /// <summary>
    /// Changes one section of a draft, and is refused on anything but a draft. An edit that leaves the content hash
    /// and the notes unchanged is not an amendment, and raises no event.
    /// </summary>
    private InstanceSpecVersion Amend(Guid versionId, Guid? modifiedByUserId, Action<InstanceSpecVersion> change)
    {
        EnsureAcceptingNewVersions();

        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException($"Version '{versionId}' not found on this spec.");

        var before = (version.ContentHash, version.Description);

        change(version);

        if (before == (version.ContentHash, version.Description))
            return version;

        Touch(modifiedByUserId);
        Amended(version);
        return version;
    }

    private void Amended(InstanceSpecVersion version) =>
        RaiseDomainEvent(new InstanceSpecVersionAmendedDomainEvent(Id, version.Id, version.VersionTag, version.ContentHash));

    /// <summary>How a refusal names a version.</summary>
    public string Describe(InstanceSpecVersion version) => $"Version '{version.VersionTag}'";

    /// <summary>
    /// Removes a draft version outright and frees its tag. <c>RemoveDraft</c> refuses anything but a draft.
    /// Withdrawing a draft instead would keep its tag reserved forever.
    /// </summary>
    public void DiscardDraftVersion(Guid versionId, Guid? modifiedByUserId)
    {
        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException(
                $"Version '{versionId}' not found on this spec.");

        var tag = version.VersionTag;

        RemoveDraft(versionId, modifiedByUserId);

        RaiseDomainEvent(new InstanceSpecVersionDiscardedDomainEvent(Id, versionId, tag));
    }

    // ── Release suspension ──

    /// <summary>
    /// When releases of this subject were suspended; null while they may go. Not versioned: it declares nothing about
    /// how the subject runs (see ADR015).
    /// </summary>
    public DateTimeOffset? ReleasesSuspendedAt { get; private set; }

    public Guid? ReleasesSuspendedByUserId { get; private set; }

    /// <summary>Why, in the words of whoever suspended them. A release that waits on the suspension shows it.</summary>
    public string? ReleaseSuspensionReason { get; private set; }

    private readonly List<Guid> _suspendedEnvironmentIds = [];

    /// <summary>
    /// The environments the suspension covers. Empty, with no stages either, means every environment.
    /// </summary>
    public IReadOnlyList<Guid> SuspendedEnvironmentIds => _suspendedEnvironmentIds.AsReadOnly();

    private readonly List<string> _suspendedStages = [];

    /// <summary>
    /// The stages the suspension covers, by value (<c>prod</c>, <c>staging</c>). Empty, with no environments either,
    /// means every environment.
    /// </summary>
    public IReadOnlyList<string> SuspendedStages => _suspendedStages.AsReadOnly();

    public bool ReleasesSuspended => ReleasesSuspendedAt is not null;

    public bool SuspendsReleasesInto(Guid environmentId, EnvironmentStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        return ReleasesSuspended
               && ((_suspendedEnvironmentIds.Count == 0 && _suspendedStages.Count == 0)
                   || _suspendedEnvironmentIds.Contains(environmentId)
                   || _suspendedStages.Contains(stage.Value, StringComparer.Ordinal));
    }

    /// <summary>
    /// Stops this subject's releases at the stops the scope covers until they are resumed. Suspending again replaces
    /// the scope and the reason.
    /// </summary>
    public void SuspendReleases(
        string reason,
        IEnumerable<Guid>? environmentIds,
        IEnumerable<string>? stages,
        Guid? suspendedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("Say why releases are suspended — whoever resumes them needs to know.");

        // Parsed so a stage nobody has is refused here rather than suspending nothing.
        var covered = (stages ?? []).Select(stage => EnvironmentStage.Parse(stage).Value).Distinct().ToList();

        ReleasesSuspendedAt ??= DateTimeOffset.UtcNow;
        ReleasesSuspendedByUserId = suspendedByUserId;
        ReleaseSuspensionReason = reason.Trim();
        _suspendedEnvironmentIds.Clear();
        _suspendedEnvironmentIds.AddRange((environmentIds ?? []).Distinct());
        _suspendedStages.Clear();
        _suspendedStages.AddRange(covered);
        Touch(suspendedByUserId);

        RaiseDomainEvent(new InstanceSpecReleasesSuspendedDomainEvent(Id, SubjectRef.Id, ReleaseSuspensionReason));
    }

    /// <summary>Lets this subject's releases go on from where each stopped.</summary>
    public void ResumeReleases(Guid? resumedByUserId)
    {
        if (!ReleasesSuspended)
            return;

        ReleasesSuspendedAt = null;
        ReleasesSuspendedByUserId = null;
        ReleaseSuspensionReason = null;
        _suspendedEnvironmentIds.Clear();
        _suspendedStages.Clear();
        Touch(resumedByUserId);

        RaiseDomainEvent(new InstanceSpecReleasesResumedDomainEvent(Id, SubjectRef.Id));
    }

    // ── Versioning hooks ──

    protected override void OnVersionPublished(InstanceSpecVersion version) =>
        RaiseDomainEvent(new InstanceSpecVersionPublishedDomainEvent(
            Id, Type.ToString(), SubjectRef.Id, version.Id, version.VersionTag));

    protected override void OnVersionStatusChanged(
        InstanceSpecVersion version,
        VersionStatus previousStatus) =>
        RaiseDomainEvent(new InstanceSpecVersionStatusChangedDomainEvent(
            Id, version.Id, version.VersionTag,
            previousStatus.ToString(), version.Status.ToString(), version.StatusReason));

    protected override string DescribeSelf() => $"spec for {Type.ToString().ToLowerInvariant()} {SubjectRef.Id}";
}
