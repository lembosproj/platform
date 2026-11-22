using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;

/// <summary>
/// The workload a placement is being resolved for, flattened to the attributes a
/// <see cref="WorkloadSelector"/> filters on.
/// </summary>
/// <param name="BusinessDomainRef">
/// The BusinessDomain above the system, already resolved by the caller. For a nested domain, the caller has walked the
/// chain.
/// </param>
/// <param name="OwnerRef">The Group accountable for the workload.</param>
/// <param name="BlueprintType">The type of the blueprint that the catalog entry names.</param>
public sealed record WorkloadContext(
    EntityRef SubjectRef,
    EntityRef? SystemRef,
    EntityRef? BusinessDomainRef,
    EntityRef? OwnerRef,
    BlueprintType BlueprintType);

/// <summary>
/// An environment a workload might be placed into, described by the attributes a
/// <see cref="EnvironmentSelector"/> filters on plus the slots it currently offers.
/// </summary>
/// <remarks>
/// A flat record, not the <c>Environment</c> aggregate, so resolution stays a pure function. The Application layer
/// does the lookups and passes the results in.
/// </remarks>
/// <param name="Slots">The slots its effective version declares, in declared order.</param>
/// <param name="LiveSlots">
/// Names of the slots whose <c>SlotInstance</c> is Live. A declared slot missing from this set is not built yet.
/// </param>
/// <param name="DrainingSlots">
/// Names of the slots being emptied, read from their <c>SlotInstance</c>s. A placement there is reported as draining,
/// not counted as available.
/// </param>
public sealed record EnvironmentCandidate(
    EntityRef EnvironmentRef,
    EnvironmentType EnvironmentType,
    EnvironmentStage Stage,
    IReadOnlyList<SlotDefinition> Slots,
    IReadOnlySet<string> LiveSlots,
    IReadOnlySet<string> DrainingSlots);

/// <summary>
/// Resolves which environments a workload may occupy, and in how many slots, by matching
/// <see cref="PlacementRule"/>s against a <see cref="WorkloadContext"/>.
/// </summary>
/// <remarks>
/// A stateless domain service, because it coordinates several aggregates and belongs to none (ADR003). Rule
/// precedence is a total order: most specific match first, then higher priority, then name. Otherwise the same
/// workload could place differently on two runs.
/// </remarks>
public static class PlacementResolver
{
    /// <summary>
    /// The active rules that apply to this workload and environment, in the order they should be considered.
    /// </summary>
    public static IReadOnlyList<PlacementRule> RulesFor(
        WorkloadContext workload,
        EnvironmentCandidate environment,
        IEnumerable<PlacementRule> rules)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(rules);

        return
        [
            .. rules
                .Where(rule => rule.IsActive)
                .Where(rule => rule.WorkloadSelector.Matches(
                    workload.BusinessDomainRef,
                    workload.SystemRef,
                    workload.SubjectRef,
                    workload.OwnerRef,
                    workload.BlueprintType))
                .Where(rule => rule.EnvironmentSelector.Matches(
                    environment.EnvironmentRef,
                    environment.EnvironmentType,
                    environment.Stage))
                .OrderByDescending(rule => rule.Specificity)
                .ThenByDescending(rule => rule.Priority)
                .ThenBy(rule => rule.Name.ToString(), StringComparer.Ordinal)
        ];
    }

    /// <summary>Which slots of one environment a workload should occupy.</summary>
    /// <remarks>
    /// The single most specific rule governs, never the union of matches (ADR005). A
    /// <see cref="PlacementMode.Deny"/> rule wins by being more specific, never by being a deny.
    /// <para>
    /// Slots that are not live, and draining slots, are excluded whatever was asked for. Draining slots are reported
    /// apart, as <see cref="PlacementResolution.DrainingSlots"/>. A cordoned slot stays in: what is deployed there is
    /// kept, and whether something new may land is the caller's check on the slot's state.
    /// </para>
    /// </remarks>
    /// <param name="wantedSlots">
    /// The slots of this environment that the workload asked for, by name: its intent's entry here. Null asks "where
    /// could it go" instead, and considers every declared slot.
    /// </param>
    public static PlacementResolution ResolveFor(
        WorkloadContext workload,
        EnvironmentCandidate environment,
        IEnumerable<PlacementRule> rules,
        IReadOnlyCollection<string>? wantedSlots = null)
    {
        var applicable = RulesFor(workload, environment, rules);

        if (applicable.Count == 0)
            return PlacementResolution.NoRuleMatched(workload, environment);

        var governing = applicable[0];

        if (!governing.Admits)
            return PlacementResolution.Denied(workload, environment, governing);

        // What the workload asked for, in the environment's declared order rather than the order it
        // was written, so two versions naming the same slots resolve identically. A name the
        // environment no longer declares cannot be placed and is reported rather than dropped: it is
        // a slot the version wants and cannot reach.
        var normalised = wantedSlots?.Select(SlotDefinition.NormaliseName).ToHashSet(StringComparer.Ordinal);

        var asked = normalised is null
            ? environment.Slots
            : [.. environment.Slots.Where(slot => normalised.Contains(slot.Name))];

        var undeclared = normalised is null
            ? []
            : normalised
                .Where(name => environment.Slots.All(slot => slot.Name != name))
                .Order(StringComparer.Ordinal)
                .ToList();

        // What the rule still permits of it. A restriction reduces a request; it does not make one,
        // which is why a rule with none imposes nothing rather than defaulting to a shape of its own.
        var selected = governing.PermittedOf(environment.EnvironmentRef, asked);

        var draining = selected
            .Where(slot => environment.DrainingSlots.Contains(slot.Name))
            .Select(slot => slot.Name)
            .ToList();

        var available = selected
            .Where(slot => !environment.DrainingSlots.Contains(slot.Name) && environment.LiveSlots.Contains(slot.Name))
            .Select(slot => slot.Name)
            .ToList();

        var unbuilt = selected
            .Where(slot => !environment.DrainingSlots.Contains(slot.Name) && !environment.LiveSlots.Contains(slot.Name))
            .Select(slot => slot.Name)
            .ToList();

        return new PlacementResolution(
            workload,
            environment,
            governing,
            available,
            SelectedButUnavailable: selected.Count - available.Count - draining.Count,
            // Reported rather than silent: a workload running in fewer places than it declared is a
            // fact its author has to be able to see, and the rule that did it has a name.
            ClampedAway: asked.Count - selected.Count)
        {
            UndeclaredSlots = undeclared,
            DrainingSlots = draining,
            UnbuiltSlots = unbuilt
        };
    }

    /// <summary>
    /// One resolution per candidate environment. An environment that no rule admits is not an error: its resolution
    /// has no slots.
    /// </summary>
    public static IReadOnlyList<PlacementResolution> Resolve(
        WorkloadContext workload,
        IEnumerable<EnvironmentCandidate> environments,
        IEnumerable<PlacementRule> rules,
        Func<EnvironmentCandidate, IReadOnlyCollection<string>?>? wantedFor = null)
    {
        ArgumentNullException.ThrowIfNull(environments);

        var ruleList = rules as IReadOnlyList<PlacementRule> ?? [.. rules];

        return
        [
            .. environments.Select(environment =>
                ResolveFor(workload, environment, ruleList, wantedFor?.Invoke(environment)))
        ];
    }
}

/// <summary>
/// The outcome of resolving one workload against one environment, with the rule that governed it. A workflow records
/// it, so "why was this allowed here" can be answered after the rules change.
/// </summary>
/// <param name="ClampedAway">
/// How many slots the workload asked for that the governing rule does not permit. Zero in the ordinary case.
/// </param>
public sealed record PlacementResolution(
    WorkloadContext Workload,
    EnvironmentCandidate Environment,
    PlacementRule? GoverningRule,
    IReadOnlyList<string> SlotNames,
    int SelectedButUnavailable,
    int ClampedAway = 0)
{
    public static PlacementResolution NoRuleMatched(
        WorkloadContext workload,
        EnvironmentCandidate environment) =>
        new(workload, environment, null, [], 0);

    public static PlacementResolution Denied(
        WorkloadContext workload,
        EnvironmentCandidate environment,
        PlacementRule governing) =>
        new(workload, environment, governing, [], 0);

    /// <summary>
    /// Slots the workload asked for that this environment does not declare. They are reported, not guessed at.
    /// </summary>
    public IReadOnlyList<string> UndeclaredSlots { get; init; } = [];

    /// <summary>
    /// Slots the workload asked for, and the rule permits, that the environment is draining. They are not in
    /// <see cref="SlotNames"/> and not counted as unavailable, because the fix is a new spec version that picks another
    /// slot, not more capacity.
    /// </summary>
    public IReadOnlyList<string> DrainingSlots { get; init; } = [];

    /// <summary>
    /// Slots the workload asked for, and the rule permits, that the environment declares and has not built yet. They
    /// are counted as unavailable. A release still plans them, and waits for the build.
    /// </summary>
    public IReadOnlyList<string> UnbuiltSlots { get; init; } = [];

    /// <summary>
    /// Whether a ceiling reduced what the workload asked for. It is not a refusal: the placement holds, in fewer places
    /// than its author declared.
    /// </summary>
    public bool WasClamped => ClampedAway > 0;

    /// <summary>Whether a rule covers this pair and permits it. It says nothing about availability.</summary>
    public bool IsAdmitted => GoverningRule is not null && GoverningRule.Admits;

    public bool IsPlaceable => IsAdmitted && SlotNames.Count > 0;

    public string Describe() =>
        $"{Workload.SubjectRef} in {Environment.EnvironmentRef} " +
        $"(stage {Environment.Stage}, {Environment.EnvironmentType})";
}
