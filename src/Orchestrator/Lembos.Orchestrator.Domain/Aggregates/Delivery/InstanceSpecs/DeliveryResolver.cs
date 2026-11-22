using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>One instance a published version says should exist, and what it should be running.</summary>
/// <param name="Values">The version's values, with this environment's layer and this slot's laid over them.</param>
public sealed record PlannedInstance(
    EntityRef EnvironmentRef,
    string SlotName,
    EntityRef BlueprintVersionRef,
    IReadOnlyList<InputValue> Values);

/// <summary>An environment the version asked for and a rule would not give it.</summary>
public sealed record RefusedEnvironment(
    EntityRef EnvironmentRef,
    Guid? GoverningRuleId,
    string? GoverningRuleName)
{
    /// <summary>
    /// Whether no rule covered the pair, as opposed to a rule refusing it. A configuration gap and a decision need
    /// different fixes.
    /// </summary>
    public bool NoRuleMatched => GoverningRuleId is null;
}

/// <summary>An environment given fewer slots than the version asked for, and the rule that did it.</summary>
public sealed record ClampedEnvironment(
    EntityRef EnvironmentRef,
    Guid GoverningRuleId,
    string GoverningRuleName,
    int ClampedAway);

/// <summary>
/// An instance the plan wants and cannot create, with the reason: a slot the version names that the environment no
/// longer declares.
/// </summary>
public sealed record UnresolvableInstance(
    EntityRef EnvironmentRef,
    string SlotName,
    string Reason);

/// <summary>
/// An instance the version asks for in a slot the environment is draining. Nothing new is built there, but the
/// version still names it, so its author has to pick another slot in a new version.
/// </summary>
public sealed record DrainingDestination(
    EntityRef EnvironmentRef,
    string SlotName);

/// <summary>What a published version comes to, against the rules and environments in force.</summary>
public sealed record DeliveryPlan(
    IReadOnlyList<PlannedInstance> Wanted,
    IReadOnlyList<RefusedEnvironment> Refused,
    IReadOnlyList<ClampedEnvironment> Clamped)
{
    public IReadOnlyList<UnresolvableInstance> Unresolvable { get; init; } = [];

    public IReadOnlyList<DrainingDestination> Draining { get; init; } = [];

    /// <summary>
    /// Instances the version asks for in slots the environment declares and has not built yet. They are wanted once
    /// the environment's provision builds the slots, and a release made in the meantime waits for that.
    /// </summary>
    public IReadOnlyList<PlannedInstance> Unbuilt { get; init; } = [];
}

/// <summary>
/// What a published spec version should produce: the instances it wants, the environments it was refused, and the
/// places a rule's ceiling reduced it.
/// </summary>
/// <remarks>
/// A stateless domain service (ADR003). Like <c>PlacementResolver</c>, which it calls, it takes data already loaded,
/// so the Application layer does the lookups. Only environments the intent names are considered, and a version with
/// no intent plans nothing: a publish places what its author declared, never what a rule only permits.
/// </remarks>
public static class DeliveryResolver
{
    public static DeliveryPlan Resolve(
        InstanceSpecVersion version,
        WorkloadContext workload,
        IReadOnlyList<EnvironmentCandidate> candidates,
        IReadOnlyList<PlacementRule> rules)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(rules);

        if (version.Intent is not { } intent)
            return new DeliveryPlan([], [], []);

        var wanted = new List<PlannedInstance>();
        var refused = new List<RefusedEnvironment>();
        var clamped = new List<ClampedEnvironment>();
        var unresolvable = new List<UnresolvableInstance>();
        var draining = new List<DrainingDestination>();
        var unbuilt = new List<PlannedInstance>();

        foreach (var candidate in candidates)
        {
            // Asked for here at all? An environment the intent does not name is not this version's
            // business, admitted or otherwise.
            var entry = intent.EntryFor(candidate.EnvironmentRef);

            if (entry is null)
                continue;

            var resolution = PlacementResolver.ResolveFor(
                workload, candidate, rules, entry.SlotNames);

            // Named when the version was published and gone since. Reported on its own line, because
            // it is neither a refusal nor a clamp: nothing decided against it, there is simply nowhere
            // left by that name to put it.
            unresolvable.AddRange(resolution.UndeclaredSlots.Select(slotName => new UnresolvableInstance(
                candidate.EnvironmentRef,
                slotName,
                $"slot '{slotName}' is not declared by the environment's effective version")));

            if (!resolution.IsAdmitted)
            {
                refused.Add(new RefusedEnvironment(
                    candidate.EnvironmentRef,
                    resolution.GoverningRule?.Id,
                    resolution.GoverningRule?.Name.ToString()));
                continue;
            }

            draining.AddRange(resolution.DrainingSlots.Select(slotName =>
                new DrainingDestination(candidate.EnvironmentRef, slotName)));

            if (resolution is { WasClamped: true, GoverningRule: { } governing })
            {
                clamped.Add(new ClampedEnvironment(
                    candidate.EnvironmentRef,
                    governing.Id,
                    governing.Name.ToString(),
                    resolution.ClampedAway));
            }

            // Per slot: the version's values, the environment's over them, then the slot's own.
            foreach (var slotName in resolution.SlotNames)
            {
                wanted.Add(new PlannedInstance(
                    candidate.EnvironmentRef,
                    slotName,
                    version.BlueprintVersionRef,
                    version.ValuesFor(candidate.EnvironmentRef, slotName)));
            }

            foreach (var slotName in resolution.UnbuiltSlots)
            {
                unbuilt.Add(new PlannedInstance(
                    candidate.EnvironmentRef,
                    slotName,
                    version.BlueprintVersionRef,
                    version.ValuesFor(candidate.EnvironmentRef, slotName)));
            }
        }

        return new DeliveryPlan(wanted, refused, clamped)
        {
            Unresolvable = unresolvable,
            Draining = draining,
            Unbuilt = unbuilt
        };
    }
}
