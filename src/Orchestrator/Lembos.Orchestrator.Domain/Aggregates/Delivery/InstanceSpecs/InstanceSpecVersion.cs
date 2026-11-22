using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// One immutable version of a component's or resource's declaration: the blueprint version it runs, the values it
/// supplies for that blueprint's inputs, where it wants to run, the path its releases walk and, for a resource, its
/// retention.
/// </summary>
/// <remarks>
/// It has no fixed workload fields, such as a replica count or ports: the blueprint's inputs are the contract. It names
/// environments and slots, never a cluster or a concrete size. Workload instances pin a version, so a value change
/// takes effect only through a new version, never on the next unrelated deployment.
/// </remarks>
public class InstanceSpecVersion : VersionEntity
{
    /// <summary>
    /// The blueprint version this version runs everywhere it lands, and the schema its values are checked against.
    /// One field for both, so the values are checked against exactly what runs.
    /// </summary>
    public EntityRef BlueprintVersionRef { get; private set; } = null!;

    /// <summary>Where this version wants to run, slot by slot. Null when it names nowhere.</summary>
    public PlacementIntent? Intent { get; private set; }

    /// <summary>
    /// The path this version's releases walk. Null when the author draws none: a release then walks the path made
    /// from the intent (<see cref="IntentReleasePath"/>, ADR015).
    /// </summary>
    public ReleaseGraph? ReleaseGraph { get; private set; }

    /// <summary>This resource's retention; null for a component.</summary>
    public RetentionPolicy? Retention { get; private set; }


    private readonly List<InputValue> _inputValues = [];

    /// <summary>
    /// The values this version supplies for its blueprint's inputs, named by input rather than by position. These are
    /// Common: an environment's or a slot's layer lies over them.
    /// </summary>
    /// <remarks>
    /// The aggregate checks only that each value is coherent and that no input is filled twice. Whether the spec side
    /// may fill an input is checked in the application layer, where the blueprint version can be loaded.
    /// </remarks>
    public IReadOnlyList<InputValue> InputValues => _inputValues.AsReadOnly();

    /// <summary>
    /// An alias for <see cref="Infrastructure.InfrastructureEntityTypes.BlueprintVersion"/>, so the value is declared
    /// once, by the slice that owns blueprint versions.
    /// </summary>
    public const string BlueprintVersionRefType = Infrastructure.InfrastructureEntityTypes.BlueprintVersion;

    /// <summary>
    /// The reference type a <c>DesiredState</c> pins a spec version by. An alias for
    /// <see cref="DeliveryEntityTypes.InstanceSpecVersion"/>, so the value is declared once, with the other Delivery
    /// types.
    /// </summary>
    public const string SpecVersionRefType = DeliveryEntityTypes.InstanceSpecVersion;

    // EF Core
    protected InstanceSpecVersion() { }

    public InstanceSpecVersion(
        Guid instanceSpecId,
        InstanceSpecType type,
        string versionTag,
        EntityRef blueprintVersionRef,
        string? description,
        Guid? createdById,
        IEnumerable<InputValue>? inputValues = null,
        PlacementIntent? intent = null,
        RetentionPolicy? retention = null,
        ReleaseGraph? releaseGraph = null)
        : base(instanceSpecId, versionTag, contentHash: null, description, createdById)
    {
        BlueprintVersionRef = EnsureBlueprintVersion(
            blueprintVersionRef,
            "A spec version must name the blueprint version it was written against.");

        Intent = intent;
        Retention = EnsureRetentionFits(type, retention);
        // Any spec may walk a graph: a component's is walked by a release, a resource's by the version itself
        // (ADR015). A new major version of a database is a change an author wants in dev before production as much as
        // a component's is.
        ReleaseGraph = releaseGraph;

        AddInputValues(inputValues);

        SetContentHash(BuildContentHash());
    }

    /// <summary>
    /// Refuses retention on a component. A resource without retention gets <see cref="RetentionPolicy.Protected"/>,
    /// because the safe answer to "may this database be destroyed" is no until somebody says otherwise.
    /// </summary>
    private static RetentionPolicy? EnsureRetentionFits(InstanceSpecType type, RetentionPolicy? retention)
    {
        if (type == InstanceSpecType.Component)
        {
            return retention is null
                ? null
                : throw new OrchestratorDomainException(
                    "A component spec carries no retention policy. Stopping a component destroys "
                    + "nothing, and a protection set here would read as a guarantee the platform is "
                    + "not making.");
        }

        return retention ?? RetentionPolicy.Protected;
    }

    private static EntityRef EnsureBlueprintVersion(EntityRef reference, string? missingMessage)
    {
        if (reference is null)
            throw new OrchestratorDomainException(
                missingMessage ?? "A blueprint version reference is required.");

        if (reference.Type != BlueprintVersionRefType)
            throw new OrchestratorDomainException(
                $"A spec version names a blueprint version, not '{reference.Type}'.");

        return reference;
    }

    /// <summary>
    /// What this version supplies in one environment: Common, with that environment's layer over it and, when
    /// <paramref name="slotName"/> is given, that slot's layer over both (see <see cref="InputLayering"/>).
    /// </summary>
    public IReadOnlyList<InputValue> ValuesFor(EntityRef environmentRef, string? slotName = null)
    {
        if (Intent?.EntryFor(environmentRef) is not { } entry)
            return InputValues;

        // Each layer over the one above, by its own rules (InputLayering): the environment's over Common, the slot's
        // over that.
        var values = InputLayering.Over(_inputValues, entry.InputOverrides, entry.EnvironmentRules);

        return slotName is null ? values : InputLayering.Over(values, entry.OverridesFor(slotName), entry.RulesFor(slotName));
    }

    /// <summary>This version's own (Common) value for one input, or null. No layer is applied.</summary>
    public InputValue? FindValue(string name) =>
        _inputValues.FirstOrDefault(value =>
            string.Equals(value.Name, name, StringComparison.Ordinal));

    // ── Content mutation (draft only) ──

    /// <summary>
    /// Copies another version's declaration into this draft, but not its tag or notes. Each value is copied, because a
    /// value is a row that belongs to one version.
    /// </summary>
    internal void CopyContentFrom(InstanceSpecType type, InstanceSpecVersion seed)
    {
        EnsureContentMutable();

        BlueprintVersionRef = seed.BlueprintVersionRef;
        Intent = seed.Intent;
        ReleaseGraph = seed.ReleaseGraph;
        Retention = EnsureRetentionFits(type, seed.Retention?.Copy());

        _inputValues.Clear();
        AddInputValues(seed._inputValues.Select(value => value.Copy()));

        SetContentHash(BuildContentHash());
    }

    public void UpdateBlueprintVersionRef(EntityRef blueprintVersionRef)
    {
        EnsureContentMutable();

        BlueprintVersionRef = EnsureBlueprintVersion(
            blueprintVersionRef,
            "A spec version must say which blueprint version it was written against.");

        SetContentHash(BuildContentHash());
    }

    public void UpdateIntent(PlacementIntent? intent)
    {
        EnsureContentMutable();
        Intent = intent;
        SetContentHash(BuildContentHash());
    }

    public void UpdateRetention(InstanceSpecType type, RetentionPolicy? retention)
    {
        EnsureContentMutable();
        Retention = EnsureRetentionFits(type, retention);
        SetContentHash(BuildContentHash());
    }

    public void UpdateReleaseGraph(ReleaseGraph? releaseGraph)
    {
        EnsureContentMutable();
        ReleaseGraph = releaseGraph;
        SetContentHash(BuildContentHash());
    }

    public void ReplaceInputValues(IEnumerable<InputValue>? inputValues)
    {
        EnsureContentMutable();
        _inputValues.Clear();
        AddInputValues(inputValues);
        SetContentHash(BuildContentHash());
    }

    private void AddInputValues(IEnumerable<InputValue>? inputValues)
    {
        if (inputValues is null)
            return;

        foreach (var value in inputValues.Where(value => value is not null))
        {
            // Two values for one property is ambiguous in a way no resolution order fixes — the
            // second is either a correction the author forgot to make in place, or a mistake, and
            // the platform cannot tell which.
            if (_inputValues.Any(existing =>
                    string.Equals(existing.Name, value.Name, StringComparison.Ordinal)))
            {
                throw new OrchestratorDomainException(
                    $"Duplicate input value '{value.Name}' — a property is filled once.");
            }

            value.AssignOwner(Id);
            _inputValues.Add(value);
        }
    }

    private string BuildContentHash()
    {
        // Every decidable field, because the hash is what says two versions declare the same thing —
        // and a version that runs a different blueprint version or wants different environments is not the same
        // declaration however identical its input values are.
        var payload = string.Join('|',
            [
                BlueprintVersionRef.ToString(),
                Intent?.ToString() ?? "-",
                Retention?.ToString() ?? "-",
                ReleaseGraph?.ToString() ?? "-",
                .. _inputValues.Select(value => value.ToString()).Order(StringComparer.Ordinal)
            ]);

        return $"sha256:{Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)))}";
    }
}
