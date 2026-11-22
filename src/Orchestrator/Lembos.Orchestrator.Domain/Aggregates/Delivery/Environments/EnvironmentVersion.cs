using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// One immutable declaration of what an environment is: its blueprint version, the targets that may host it, the slots
/// it offers, and the outputs it publishes to whatever runs on it.
/// </summary>
/// <remarks>
/// A <c>SlotInstance</c> records which version realised it, so the reason a cluster has its shape survives later
/// changes to the environment.
/// </remarks>
public class EnvironmentVersion : VersionEntity
{
    /// <summary>
    /// The environment blueprint version that builds the foundation, the slot level of each slot, and the execution
    /// targets the two generate. It is one reference for both levels (ADR005).
    /// </summary>
    /// <remarks>
    /// It is required because the blueprint promises the outputs that everything placed in the environment reads
    /// (ADR014).
    /// </remarks>
    public EntityRef BlueprintVersionRef { get; private set; } = null!;

    private readonly List<EnvironmentTarget> _targets = [];

    /// <summary>
    /// The execution targets that work in this environment reaches, each under the key a module asks for it by. Every
    /// slot inherits them (ADR011).
    /// </summary>
    public IReadOnlyList<EnvironmentTarget> Targets => _targets.AsReadOnly();

    /// <summary>Whether a slot may name targets of its own in place of, or beside, <see cref="Targets"/>.</summary>
    /// <remarks>Off by default, so an author spreads one environment across accounts only on purpose.</remarks>
    public bool AllowsCrossTargetSlots { get; private set; }

    private readonly List<string> _requiredCapabilities = [];

    /// <summary>
    /// Claims that every target hosting this environment must advertise, such as <c>pci-dss</c> or <c>gpu</c>.
    /// </summary>
    /// <remarks>
    /// Whether a target can run the blueprint at all is not a claim. The platform derives it from the target's type and
    /// the blueprint's tool.
    /// </remarks>
    public IReadOnlyList<string> RequiredCapabilities => _requiredCapabilities.AsReadOnly();

    private readonly List<SlotDefinition> _slots = [];

    /// <summary>Always at least one: a version with none gets the default slot.</summary>
    public IReadOnlyList<SlotDefinition> Slots => _slots.AsReadOnly();

    private readonly List<EnvironmentOutput> _declaredOutputs = [];

    /// <summary>
    /// The authored half of what any blueprint may read as <c>environment.outputs.*</c>. The builds write the produced
    /// half onto the slot instance.
    /// </summary>
    public IReadOnlyList<EnvironmentOutput> DeclaredOutputs => _declaredOutputs.AsReadOnly();

    private readonly List<InputValue> _inputValues = [];

    /// <summary>Values this version supplies for the foundation's inputs of its blueprint version.</summary>
    public IReadOnlyList<InputValue> InputValues => _inputValues.AsReadOnly();


    // EF Core
    protected EnvironmentVersion() { }

    public EnvironmentVersion(
        Guid environmentId,
        string versionTag,
        EntityRef blueprintVersionRef,
        IEnumerable<EnvironmentTarget> targets,
        IEnumerable<string>? requiredCapabilities,
        bool allowsCrossTargetSlots,
        IEnumerable<SlotDefinition>? slots,
        IEnumerable<EnvironmentOutput>? declaredOutputs,
        IEnumerable<InputValue>? inputValues,
        string? description,
        Guid? createdById)
        : base(environmentId, versionTag, contentHash: null, description, createdById)
    {
        BlueprintVersionRef = BlueprintVersion(blueprintVersionRef);
        AllowsCrossTargetSlots = allowsCrossTargetSlots;

        foreach (var target in targets ?? [])
            SetTargetEntry(null, target);

        EnsureTargetSet();

        AddRequiredCapabilities(requiredCapabilities);

        AddSlots(slots);
        AddDeclaredOutputs(declaredOutputs);
        AddInputValues(inputValues);

        // An environment offering no slot can hold nothing, so publishing one would look like
        // configuring an environment while leaving it unable to receive anything. A version that
        // names none is taken to mean the single implicit slot rather than being refused, so an
        // environment that is simply not subdivided needs no ceremony.
        if (_slots.Count == 0)
            _slots.Add(SlotDefinition.Default());

        SetContentHash(BuildContentHash());
    }

    // ── A draft, section by section (ADR017) ──
    //
    // Each section is saved on its own, so two people shaping one draft do not overwrite each other. A section
    // keeps the rules it owns at write; the ones spanning sections — values against the blueprint's inputs, slots
    // against its dimensions — are the readiness band's and publishing's, where they already run.

    /// <summary>Copies everything <paramref name="seed"/> declares. A draft started from a version does this.</summary>
    internal void CopyContentFrom(EnvironmentVersion seed)
    {
        EnsureContentMutable();

        BlueprintVersionRef = seed.BlueprintVersionRef;
        AllowsCrossTargetSlots = seed.AllowsCrossTargetSlots;

        _targets.Clear();
        _targets.AddRange(seed._targets);

        _requiredCapabilities.Clear();
        _requiredCapabilities.AddRange(seed._requiredCapabilities);
        _slots.Clear();
        _slots.AddRange(seed._slots);
        _declaredOutputs.Clear();
        _declaredOutputs.AddRange(seed._declaredOutputs);

        // Rows of their own: a value belongs to one version, and two versions holding one would be two owners.
        _inputValues.Clear();
        AddInputValues(seed._inputValues.Select(value => value.Copy()));

        SetContentHash(BuildContentHash());
    }

    /// <summary>
    /// Values written for the previous blueprint version are kept, so switching back loses nothing. The readiness band
    /// and publishing report a value that the new version does not accept.
    /// </summary>
    internal void SetBlueprintVersion(EntityRef blueprintVersionRef)
    {
        var chosen = BlueprintVersion(blueprintVersionRef);
        Revise(() => BlueprintVersionRef = chosen);
    }

    internal void SetHosting(IEnumerable<string>? requiredCapabilities, bool allowsCrossTargetSlots)
    {
        Revise(() =>
        {
            AllowsCrossTargetSlots = allowsCrossTargetSlots;
            _requiredCapabilities.Clear();
            AddRequiredCapabilities(requiredCapabilities);

            // The slots again, since whether one may name its own target follows from these.
            ReplaceSlots([.. _slots]);
        });
    }

    /// <summary>Adds a target, or replaces the one under <paramref name="replacing"/>.</summary>
    /// <remarks>
    /// Adding under a key that is already named is refused, not taken as a replacement. A replacement would move an
    /// account that the author did not open.
    /// </remarks>
    internal void SetTarget(TargetKey? replacing, EnvironmentTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        Revise(() =>
        {
            SetTargetEntry(replacing, target);

            // The slots again: an entry a slot names in place of this one may now say nothing different.
            ReplaceSlots([.. _slots]);
        });
    }

    internal void RemoveTarget(TargetKey key)
    {
        Revise(() =>
        {
            var at = _targets.FindIndex(target => target.Key == key);

            if (at < 0)
                throw new OrchestratorDomainException($"This draft names no target for {key}.");
            if (_targets.Count == 1)
                throw new OrchestratorDomainException($"{key} is the only target this draft names, and a version runs somewhere.");

            _targets.RemoveAt(at);
        });
    }

    private void SetTargetEntry(TargetKey? replacing, EnvironmentTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        var at = replacing is { } key ? _targets.FindIndex(existing => existing.Key == key) : -1;

        if (replacing is not null && at < 0)
            throw new OrchestratorDomainException($"This draft names no target for {replacing}.");

        if (at >= 0)
            _targets.RemoveAt(at);

        // Two entries under one key would give a module two answers for one provider configuration.
        if (_targets.Any(existing => existing.Key == target.Key))
            throw new OrchestratorDomainException($"This draft already names a target for {target.Key}.");

        _targets.Add(target);
    }

    /// <summary>
    /// Adds a slot, or replaces the one named <paramref name="replacing"/>, which renames it where the names differ.
    /// </summary>
    /// <remarks>
    /// The first named slot added beside an untouched implicit default takes its place. Otherwise the author would have
    /// to remove a default they never added. A default that the version in force realises must still drain before it
    /// goes, and publishing reports that.
    /// </remarks>
    internal void SetSlot(string? replacing, SlotDefinition slot)
    {
        ArgumentNullException.ThrowIfNull(slot);

        Revise(() =>
        {
            var slots = _slots.ToList();
            var at = slots.FindIndex(existing =>
                string.Equals(existing.Name, replacing ?? slot.Name, StringComparison.Ordinal));

            if (replacing is not null && at < 0)
                throw new OrchestratorDomainException($"This draft declares no slot '{replacing}'.");

            if (at >= 0)
            {
                slots[at] = slot;

                // A slot renamed keeps its place in the order: the slots that depended on it depend on it under its new name.
                if (replacing is not null && replacing != slot.Name)
                {
                    slots = [.. slots.Select(other => other.DependsOn.Contains(replacing)
                        ? other.DependingOn(other.DependsOn.Select(name => name == replacing ? slot.Name : name))
                        : other)];
                }
            }
            else
            {
                if (!slot.IsDefault && slots is [{ IsDefault: true } untouched] && untouched.Equals(SlotDefinition.Default()))
                    slots.Clear();

                slots.Add(slot);
            }

            ReplaceSlots(slots);
        });
    }

    /// <summary>
    /// Replaces the whole slot order: the slots that each slot depends on. A slot that is not named depends on none
    /// (<see cref="SlotOrder"/>).
    /// </summary>
    internal void SetSlotOrder(IReadOnlyDictionary<string, IReadOnlyList<string>> dependsOn)
    {
        ArgumentNullException.ThrowIfNull(dependsOn);

        Revise(() =>
        {
            var named = dependsOn.ToDictionary(
                pair => SlotDefinition.NormaliseName(pair.Key), pair => pair.Value, StringComparer.Ordinal);

            if (named.Keys.Concat(named.Values.SelectMany(before => before.Select(SlotDefinition.NormaliseName)))
                    .FirstOrDefault(name => _slots.All(slot => slot.Name != name)) is { } stray)
                throw new OrchestratorDomainException($"This draft declares no slot '{stray}'.");

            ReplaceSlots([.. _slots.Select(slot => slot.DependingOn(named.GetValueOrDefault(slot.Name) ?? []))]);
        });
    }

    internal void RemoveSlot(string name)
    {
        Revise(() =>
        {
            var slots = _slots.ToList();

            if (slots.RemoveAll(slot => string.Equals(slot.Name, name?.Trim().ToLowerInvariant(), StringComparison.Ordinal)) == 0)
                throw new OrchestratorDomainException($"This draft declares no slot '{name?.Trim()}'.");

            // The slots that depended on it lose only it: they still depend on whatever else they named.
            var removed = name!.Trim().ToLowerInvariant();
            slots = [.. slots.Select(slot => slot.DependsOn.Contains(removed) ? slot.DependingOn(slot.DependsOn.Where(other => other != removed)) : slot)];

            ReplaceSlots(slots);
        });
    }

    internal void SetDeclaredOutput(EnvironmentOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);

        Revise(() =>
        {
            var at = _declaredOutputs.FindIndex(existing => string.Equals(existing.Name, output.Name, StringComparison.Ordinal));

            if (at >= 0)
                _declaredOutputs[at] = output;
            else
                _declaredOutputs.Add(output);
        });
    }

    internal void RemoveDeclaredOutput(string name)
    {
        Revise(() =>
        {
            if (_declaredOutputs.RemoveAll(output => string.Equals(output.Name, name?.Trim(), StringComparison.Ordinal)) == 0)
                throw new OrchestratorDomainException($"This draft declares no output '{name?.Trim()}'.");
        });
    }

    internal void SetInputValue(InputValue value)
    {
        ArgumentNullException.ThrowIfNull(value);

        Revise(() =>
        {
            _inputValues.RemoveAll(existing => string.Equals(existing.Name, value.Name, StringComparison.Ordinal));
            AddInputValues([value]);
        });
    }

    /// <summary>
    /// Replaces everything the draft supplies for one input, the input and each of its parts, with what is given. An
    /// input answered one part at a time is then saved as one change.
    /// </summary>
    internal void ReplaceInput(string input, IEnumerable<InputValue> values)
    {
        var name = input.Trim();
        var given = values.ToList();

        if (given.FirstOrDefault(value => !ValuePath.IsUnder(value.Name, name)) is { } stray)
            throw new OrchestratorDomainException($"'{stray.Name}' is not a part of '{name}'.");

        Revise(() =>
        {
            _inputValues.RemoveAll(existing => ValuePath.IsUnder(existing.Name, name));
            AddInputValues(given);
        });
    }

    internal void ClearInputValue(string name)
    {
        Revise(() =>
        {
            if (_inputValues.RemoveAll(value => string.Equals(value.Name, name?.Trim(), StringComparison.Ordinal)) == 0)
                throw new OrchestratorDomainException($"This draft supplies no value for '{name?.Trim()}'.");
        });
    }

    /// <summary>
    /// Applies one section's change, and puts everything back if a rule refuses it. The aggregate has no transaction to
    /// roll back, so a refusal halfway through would leave a draft that no caller asked for.
    /// </summary>
    private void Revise(Action change)
    {
        EnsureContentMutable();

        var (blueprint, crossTarget) = (BlueprintVersionRef, AllowsCrossTargetSlots);
        List<EnvironmentTarget> targets = [.. _targets];
        List<string> capabilities = [.. _requiredCapabilities];
        List<SlotDefinition> slots = [.. _slots];
        List<EnvironmentOutput> outputs = [.. _declaredOutputs];
        List<InputValue> values = [.. _inputValues];

        try
        {
            change();
            EnsureTargetSet();
        }
        catch
        {
            (BlueprintVersionRef, AllowsCrossTargetSlots) = (blueprint, crossTarget);
            Restore(_targets, targets);
            Restore(_requiredCapabilities, capabilities);
            Restore(_slots, slots);
            Restore(_declaredOutputs, outputs);
            Restore(_inputValues, values);
            throw;
        }

        SetContentHash(BuildContentHash());

        static void Restore<T>(List<T> list, List<T> saved)
        {
            list.Clear();
            list.AddRange(saved);
        }
    }

    /// <summary>
    /// Adds the slots again through the rules a new version's slots pass. The implicit default is added where none is
    /// left.
    /// </summary>
    private void ReplaceSlots(IReadOnlyList<SlotDefinition> slots)
    {
        _slots.Clear();
        AddSlots(slots);

        if (_slots.Count == 0)
            _slots.Add(SlotDefinition.Default());
    }

    /// <summary>What the slot level of <paramref name="slot"/> is built from under this version.</summary>
    public string? SlotBuildSignature(SlotDefinition slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        return slot.BuildSignature(BlueprintVersionRef);
    }

    /// <summary>
    /// This version's targets, with each target the slot names under the same key in its place, plus the slot's added
    /// targets, in key order.
    /// </summary>
    public IReadOnlyList<EnvironmentTarget> EffectiveTargetsFor(SlotDefinition slot)
    {
        ArgumentNullException.ThrowIfNull(slot);

        return
        [
            .. _targets
                .Where(target => slot.Targets.All(own => own.Key != target.Key))
                .Concat(slot.Targets)
                .OrderBy(target => target.Key.ToString(), StringComparer.Ordinal)
        ];
    }

    /// <summary>Null where <paramref name="slot"/> reaches no target under <paramref name="key"/>.</summary>
    public EnvironmentTarget? EffectiveTargetFor(SlotDefinition slot, TargetKey key) =>
        EffectiveTargetsFor(slot).FirstOrDefault(target => target.Key == key);

    /// <summary>
    /// Whether the cluster that the environment's blueprint builds answers <paramref name="key"/>, not a named target.
    /// A
    /// blueprint that builds a cluster is its slots' <c>kubernetes</c>.
    /// </summary>
    public static bool IsBuilt(TargetKey key, bool buildsCluster) => buildsCluster && key == TargetKey.Cluster;

    /// <summary>
    /// The keys among <paramref name="needs"/> that nothing answers for <paramref name="slot"/>. Publishing refuses
    /// them, and work in that slot would fail on them.
    /// </summary>
    public IEnumerable<TargetKey> Unanswered(SlotDefinition slot, IEnumerable<TargetKey> needs, bool buildsCluster)
    {
        ArgumentNullException.ThrowIfNull(slot);
        return needs.Distinct().Where(key => !IsBuilt(key, buildsCluster) && EffectiveTargetFor(slot, key) is null);
    }

    /// <summary>
    /// The target that a generated target is reached through in <paramref name="slot"/>. It is the slot's unaliased
    /// target for the provider that <paramref name="method"/> exchanges a credential from: the account that a module's
    /// resources land in by default. Null where the slot names none, or the method exchanges nothing.
    /// </summary>
    public EnvironmentTarget? ExchangedThrough(SlotDefinition slot, CredentialMethod method) =>
        ExchangedThrough(EffectiveTargetsFor(slot), method);

    /// <summary>
    /// The same, among the targets a slot <paramref name="reaches"/>. For a bound slot, these are its binding.
    /// </summary>
    public static EnvironmentTarget? ExchangedThrough(IReadOnlyList<EnvironmentTarget> reaches, CredentialMethod method) =>
        CredentialMethodRules.Of(method).ExchangesFrom is { } parent ? reaches.FirstOrDefault(target => target.Key == new TargetKey(parent)) : null;

    /// <summary>The slots this version declares, grouped by the foundation they share.</summary>
    /// <remarks>
    /// Two slots share a landing zone when they have the same effective targets and the same dimensions. Publishing
    /// reports the grouping, so a mistyped dimension that splits a landing zone is seen where it is written, not on
    /// next month's bill.
    /// </remarks>
    public IReadOnlyList<FoundationGrouping> GroupSlotsByFoundation() =>
    [
        .. _slots
            .GroupBy(FoundationKeyFor, StringComparer.Ordinal)
            .Select(group => new FoundationGrouping(
                group.Key,
                EffectiveTargetsFor(group.First()),
                [.. group.Select(slot => slot.Name).Order(StringComparer.Ordinal)]))
            .OrderBy(grouping => grouping.Key, StringComparer.Ordinal)
    ];

    private string FoundationKeyFor(SlotDefinition slot) =>
        string.Join('|',
            [
                .. EffectiveTargetsFor(slot).Select(target => target.Signature),
                .. slot.Dimensions
                    .Select(dimension => dimension.ToString())
                    .Order(StringComparer.Ordinal)
            ]);

    public SlotDefinition? FindSlot(string name) =>
        _slots.FirstOrDefault(slot =>
            string.Equals(slot.Name, name?.Trim().ToLowerInvariant(), StringComparison.Ordinal));

    /// <summary>Slots that carry all of <paramref name="required"/>. A placement rule selects slots this way.</summary>
    public IReadOnlyList<SlotDefinition> SlotsMatching(IReadOnlyCollection<SlotDimension> required) =>
        [.. _slots.Where(slot => slot.Matches(required))];

    /// <summary>One side of the compatibility comparison.</summary>
    public IReadOnlyList<string> DeclaredOutputNames =>
        [.. _declaredOutputs.Select(output => output.Name).Order(StringComparer.Ordinal)];

    /// <summary>
    /// What this version publishes under a name for one slot. The slot's override wins. Null where the version
    /// declares nothing under the name, though a build may still produce it.
    /// </summary>
    public EnvironmentOutput? FindOutput(string name, string? slotName = null)
    {
        var slotOverride = slotName is null
            ? null
            : FindSlot(slotName)?.OutputOverrides
                .FirstOrDefault(output => string.Equals(output.Name, name, StringComparison.Ordinal));

        return slotOverride
            ?? _declaredOutputs.FirstOrDefault(output =>
                string.Equals(output.Name, name, StringComparison.Ordinal));
    }

    public IReadOnlyList<string> DescribeSlots() =>
        [.. _slots.Select(slot => slot.ToString())];

    private void AddSlots(IEnumerable<SlotDefinition>? slots)
    {
        foreach (var slot in (slots ?? []).Where(slot => slot is not null))
        {
            // Two slots of one name are two instances competing for one key, and every reader
            // would get whichever won.
            if (_slots.Any(existing => string.Equals(existing.Name, slot.Name, StringComparison.Ordinal)))
            {
                throw new OrchestratorDomainException(
                    $"This environment version already declares a slot '{slot.Name}'.");
            }

            _slots.Add(slot);
        }

        // The order names only slots this version declares, and goes somewhere: a slot depending on one it does not
        // declare would wait for nothing, and one depending on itself through others would never be reached.
        if (_slots.SelectMany(slot => slot.DependsOn.Select(before => (Slot: slot.Name, Before: before)))
                .FirstOrDefault(pair => _slots.All(other => other.Name != pair.Before)) is { Slot: { } dependent } dangling)
        {
            throw new OrchestratorDomainException(
                $"Slot '{dependent}' depends on '{dangling.Before}', which this version does not declare.");
        }

        if (SlotOrder.FindCycle(_slots.Select(slot => slot.ToOrdered())) is { } circular)
            throw new OrchestratorDomainException($"Slot '{circular}' depends on itself through the slots it depends on.");

        // Spreading one environment across accounts is a decision worth making deliberately, so it
        // is refused unless the version says so. Reported together rather than one slot at a time,
        // because an author who meant it will have written several.
        if (!AllowsCrossTargetSlots)
        {
            var crossing = _slots
                .Where(slot => slot.Targets.Any(own => !_targets.Contains(own)))
                .Select(slot => slot.Name)
                .Order(StringComparer.Ordinal)
                .ToList();

            if (crossing.Count > 0)
            {
                throw new OrchestratorDomainException(
                    $"Slot(s) {string.Join(", ", crossing)} name targets other than this " +
                    "environment's, which this version does not permit. Every slot shares the " +
                    "environment's targets unless the version allows cross-target slots.");
            }
        }
    }

    /// <summary>
    /// The version runs somewhere. Adding an entry already keeps one target per key, so this checks only the count.
    /// </summary>
    private void EnsureTargetSet()
    {
        if (_targets.Count == 0)
            throw new OrchestratorDomainException("An environment version names at least one execution target to run against.");
    }

    private void AddRequiredCapabilities(IEnumerable<string>? requiredCapabilities)
    {
        if (requiredCapabilities is null)
            return;

        _requiredCapabilities.AddRange(requiredCapabilities
            .Where(capability => !string.IsNullOrWhiteSpace(capability))
            .Select(capability => capability.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Refuses a reference that does not name a blueprint version.</summary>
    private static EntityRef BlueprintVersion(EntityRef blueprintVersionRef)
    {
        ArgumentNullException.ThrowIfNull(blueprintVersionRef);

        return blueprintVersionRef.Type == InfrastructureEntityTypes.BlueprintVersion
            ? blueprintVersionRef
            : throw new OrchestratorDomainException(
                $"An environment is built from a blueprint version, not '{blueprintVersionRef.Type}'.");
    }

    private void AddDeclaredOutputs(IEnumerable<EnvironmentOutput>? declaredOutputs)
    {
        foreach (var output in (declaredOutputs ?? []).Where(output => output is not null))
        {
            // Two definitions for one name is ambiguous in a way no resolution order fixes, and
            // every blueprint reading that name would get whichever won.
            if (_declaredOutputs.Any(existing =>
                    string.Equals(existing.Name, output.Name, StringComparison.Ordinal)))
            {
                throw new OrchestratorDomainException(
                    $"This environment version already publishes '{output.Name}'. A name has one value.");
            }

            _declaredOutputs.Add(output);
        }
    }

    private void AddInputValues(IEnumerable<InputValue>? inputValues)
    {
        foreach (var value in (inputValues ?? []).Where(value => value is not null))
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
        var payload = string.Join('|',
            [
                BlueprintVersionRef.ToString(),
                .. _targets.Select(target => target.Signature).Order(StringComparer.Ordinal),
                AllowsCrossTargetSlots ? "cross-target" : "-",
                .. _requiredCapabilities.Order(StringComparer.OrdinalIgnoreCase),
                .. _slots.Select(slot => slot.ContentSignature()).Order(StringComparer.Ordinal),
                .. _declaredOutputs.Select(output => output.ToString()).Order(StringComparer.Ordinal),
                .. _inputValues.Select(value => value.ToString()).Order(StringComparer.Ordinal)
            ]);

        return Hash(payload);
    }

    /// <summary>What this version's foundation, the landing zone every slot shares, is built from.</summary>
    /// <remarks>
    /// Drift at the foundation is measured against this, not against the whole version. Otherwise a change to one slot,
    /// or a declaration that builds nothing, such as an output, would put every slot out of date.
    /// </remarks>
    public string FoundationBuildSignature() =>
        Hash(string.Join('|',
            [
                BlueprintVersionRef.ToString(),
                .. _targets.Select(target => target.Signature).Order(StringComparer.Ordinal),
                .. _inputValues.Select(value => value.ToString()).Order(StringComparer.Ordinal)
            ]));

    internal static string Hash(string payload) =>
        $"sha256:{Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)))}";
}

/// <summary>One landing zone, and the slots that share it.</summary>
/// <param name="Targets">The targets every slot in this group reaches, which its foundation runs against.</param>
/// <param name="SlotNames">In name order.</param>
public sealed record FoundationGrouping(
    string Key,
    IReadOnlyList<EnvironmentTarget> Targets,
    IReadOnlyList<string> SlotNames);
