using Lembos.Core;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Platform.Environments;

/// <summary>
/// One slot of the environment: its name, and the instance in it, if there is one.
/// </summary>
/// <remarks>
/// A record rather than a tuple because it is bound in markup, where a tuple's <c>Item2</c> says nothing about
/// what it holds.
/// </remarks>
public sealed record SlotRow(string Name, IGetEnvironment_Environment_Instances? Instance);

/// <summary>
/// The state of an environment: its declared and realised slots, the slots that want attention, and what its builds
/// last did.
/// </summary>
/// <remarks>
/// <b>What the tabs of the environment page share, worked out outside the page.</b> It is a function of what the page
/// fetched, the environment, so a test rather than a review can pin rules such as "when this slot was built" and
/// "which slot is unwell".
/// <para>
/// The page builds it once per render. Every figure is cheap to work out, and a cache across renders would be a second
/// copy of the environment that could disagree with the first.
/// </para>
/// </remarks>
/// <param name="environment">The environment, as the page read it.</param>
public sealed class EnvironmentStanding(IGetEnvironment_Environment environment)
{
    private IReadOnlyList<string>? _slotNames;
    private IReadOnlyList<SlotRow>? _slotRows;

    public IGetEnvironment_Environment Environment => environment;

    // ── Slots ──

    /// <summary>
    /// Every slot this environment has, declared or realised.
    /// </summary>
    /// <remarks>
    /// The union of both, because either half alone hides a state that a reader needs to reach: a declared slot that
    /// nothing has realised, and an instance whose slot the version in force no longer declares.
    /// </remarks>
    public IReadOnlyList<string> SlotNames => _slotNames ??=
    [
        .. (environment.EffectiveVersion?.Slots.Select(slot => slot.Name) ?? [])
            .Concat(environment.Instances.Select(instance => instance.SlotName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>
    /// Every slot, with its instance if it has one. The slots that want attention come first.
    /// </summary>
    /// <remarks>
    /// Declared and realised slots are in one set, for the same reason that <see cref="SlotNames"/> takes the union.
    /// A reader scans the list of an environment with a dozen slots, and the broken slot should not be the eleventh
    /// row.
    /// </remarks>
    public IReadOnlyList<SlotRow> SlotRows => _slotRows ??=
    [
        .. SlotNames
            .Select(name => new SlotRow(name, InstanceIn(name)))
            .OrderByDescending(row => row.Instance is { } instance && WantsAttention(instance))
            .ThenBy(row => row.Instance is null)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
    ];

    private IGetEnvironment_Environment_Instances? InstanceIn(string slot) =>
        environment.Instances.FirstOrDefault(instance =>
            string.Equals(instance.SlotName, slot, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the version in force declares this slot at all.
    /// </summary>
    /// <remarks>
    /// A version that names no slot means the single undivided slot, so every slot name is declared under such a
    /// version. That is why an empty slot list counts as declaring the slot, not as declaring nothing.
    /// </remarks>
    public bool IsDeclared(string slot) =>
        environment.EffectiveVersion is { } version
        && (version.Slots.Count == 0
            || version.Slots.Any(declared => string.Equals(declared.Name, slot, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether a slot has an instance.</summary>
    public bool IsRealised(string slot) => InstanceIn(slot) is not null;

    /// <summary>
    /// What one version says about one slot, or null where it declares no such slot.
    /// </summary>
    /// <remarks>
    /// The slot type is the <c>EffectiveVersion</c> one for every version, and that is not a mistake: the
    /// selections share the <c>EnvironmentVersionDetail</c> fragment, so StrawberryShake generates the nested
    /// types once and names them after whichever selection it saw first.
    /// </remarks>
    public static IGetEnvironment_Environment_EffectiveVersion_Slots? DeclaredSlot(
        IEnvironmentVersionDetail? version, string slot) =>
        version?.Slots.FirstOrDefault(declared => string.Equals(declared.Name, slot, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a slot's instance has been torn down or is being torn down.</summary>
    /// <remarks>
    /// Such a slot is not unwell and has not drifted. It is gone, on purpose. Its declared state ("schedulable") or
    /// its last observation, shown beside it, would describe a slot that no longer exists.
    /// </remarks>
    public static bool IsTornDown(InstanceLifecycle lifecycle) =>
        lifecycle is InstanceLifecycle.Terminating or InstanceLifecycle.Terminated;

    /// <summary>
    /// Whether this instance wants somebody to look at it.
    /// </summary>
    /// <remarks>
    /// Drift and health are different failures. Drift means "not what was asked for", and poor health means "what was
    /// asked for, but unwell". For the question "does a reader need to stop here?" they are the same. The panel says
    /// in words which one it is.
    /// <para>
    /// A slot that was never built is not out of date. It is not standing, and the set already shows that on its own.
    /// </para>
    /// </remarks>
    public static bool WantsAttention(IGetEnvironment_Environment_Instances instance) =>
        instance is { IsStanding: true, IsOutOfDate: true } || instance.Observed.Health != HealthStatus.Healthy;

    /// <summary>The slots that a reader would want to open. Their names are shown under the set.</summary>
    public IReadOnlyList<string> Unwell =>
    [
        .. environment.Instances
            .Where(instance => !IsTornDown(instance.Lifecycle) && WantsAttention(instance))
            .Select(instance => instance.SlotName)
    ];

    // ── Where work runs ──

    /// <summary>
    /// A slot's targets, in the order that the levels built them: the registered targets that it is bound to, then the
    /// targets generated through them for every slot, then the targets generated for this slot alone.
    /// </summary>
    public IReadOnlyList<IGetEnvironment_Environment_ExecutionTargets> TargetsFor(
        IGetEnvironment_Environment_Instances instance)
    {
        var bound = instance.Targets.Select(target => target.TargetId).ToHashSet();

        return
        [
            .. environment.ExecutionTargets
                // A generated target retired with the level that made it is not somewhere this slot runs: listed,
                // it sat above the note saying there is no cluster yet, and the two contradicted each other. The
                // same target comes back into service when the level is built again.
                .Where(target => !target.IsGenerated() || target.Status != ExecutionTargetStatus.Decommissioned)
                .Where(target => target.Generated() is { } generated
                    ? bound.Contains(generated.ParentId)
                      && (generated.SlotName is null || generated.SlotName == instance.SlotName)
                    : bound.Contains(target.Id))
                .OrderBy(target => target.Generated() is { } generated ? generated.SlotName is null ? 1 : 2 : 0)
                .ThenBy(target => target.QualifiedName, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    /// How far a target is indented. The depth follows the blueprint's levels: the registered account, then what the
    /// foundation generated in it, and under that what a slot level generated as its child. A slot's target sits
    /// directly under the account when nothing was generated at the foundation.
    /// </summary>
    public static int DepthOf(
        IGetEnvironment_Environment_ExecutionTargets target,
        IReadOnlyList<IGetEnvironment_Environment_ExecutionTargets> listed) =>
        target.Generated() switch
        {
            null => 0,
            { SlotName: null } => 1,
            { ParentId: var parent } => listed.Any(candidate =>
                candidate.Generated() is { SlotName: null } shared && shared.ParentId == parent) ? 2 : 1
        };

    public static string OriginOf(IGetEnvironment_Environment_ExecutionTargets target) =>
        target.Generated() switch
        {
            null => "registered, provisioned into",
            { SlotName: null } => "generated for every slot",
            { GeneratedByType: "environment" } => "generated for this slot",
            { GeneratedByType: var by } => $"generated for this slot by {Article.Before(by)}"
        };

    /// <summary>
    /// The execution targets every slot of this environment is actually bound to, by key.
    /// </summary>
    /// <remarks>
    /// Taken from the instances rather than from the version, because a slot is bound once, when it is first built.
    /// The version says where a slot *would* land, and this says where work actually runs.
    /// <para>
    /// Null where no slot is bound yet. Also null where the slots disagree, which a version that permits cross-target
    /// slots allows. One set would then be a false summary of two, so the panels show the targets per slot.
    /// </para>
    /// </remarks>
    public IReadOnlyList<IEnvironmentTargetFields>? BoundTargets
    {
        get
        {
            var sets = environment.Instances
                .Where(instance => instance.Targets.Count > 0)
                .Select(instance => instance.Targets)
                .ToArray();

            return sets.Length > 0 && sets.Select(Signature).Distinct(StringComparer.Ordinal).Count() == 1 ? sets[0] : null;

            static string Signature(IReadOnlyList<IEnvironmentTargetFields> targets) =>
                string.Join('|', targets.Select(target => $"{target.Key}={target.TargetId}").Order(StringComparer.Ordinal));
        }
    }

    // ── What was built here ──

    /// <summary>
    /// When the deployment that this slot runs on now was made. That is its slot level's deployment or, for a slot with
    /// no level of its own, the foundation's. Null where nothing is deployed.
    /// </summary>
    /// <remarks>
    /// Read from the deployments that the server records, not worked out from builds. A build that a teardown undid is
    /// no longer deployed. And a level built by a workflow looks the same here as a level built by a run.
    /// </remarks>
    public DateTimeOffset? BuiltAt(string slot) =>
        environment.Instances
            .FirstOrDefault(instance => string.Equals(instance.SlotName, slot, StringComparison.Ordinal))
            ?.Deployment?.DeployedAt
        ?? environment.Foundation?.Deployment?.DeployedAt;

    // ── The status band ──

    /// <summary>How many slots this environment offers, declared or realised.</summary>
    public string SlotsFigure => SlotRows.Count.ToString();

    /// <summary>
    /// What is notable about the set, or "all well" where nothing is.
    /// </summary>
    /// <remarks>
    /// It never repeats the count beside it. "Slots 2 · 2 want attention" shows the same number twice in four words,
    /// and the reader then has to check whether the two agree. Where every slot is affected, the word is "all".
    /// </remarks>
    public string SlotsNote
    {
        get
        {
            var total = SlotRows.Count;

            if (Unwell is { Count: > 0 } unwell)
                return unwell.Count == total ? "all want attention" : $"{unwell.Count} want attention";

            var unbuilt = total - environment.Instances.Count(instance => !IsTornDown(instance.Lifecycle) && instance.IsStanding);

            if (unbuilt > 0)
                return unbuilt == total ? "none standing" : $"{unbuilt} not standing";

            return "all well";
        }
    }

    public string BoundTargetFigure =>
        BoundTargets switch
        {
            [{ } only] => only.Target?.QualifiedName ?? only.Key,
            { Count: var count } => $"{count} targets",
            // Told apart, because they send the reader to different places: nothing built yet is an environment
            // waiting for its first build, and slots apart is a cross-target arrangement working as asked.
            null => environment.Instances.Count == 0 ? "not built yet" : "per slot"
        };

    /// <summary>
    /// Where the figure links to: the one target, where there is exactly one. Null in every other case.
    /// </summary>
    public string? BoundTargetHref =>
        BoundTargets is [{ } only] ? EntityTypes.ExecutionTargets.HrefFor(only.TargetId) : null;
}
