using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>How much a finding matters.</summary>
/// <remarks>
/// There are three levels, not two, and the split is the one that the builder's review already makes. A blocker is the
/// author's mistake, and publishing is refused. A caution is a consequence that the author may well intend. A note is
/// a fact worth stating that nobody has to act on. Merging the last two would teach a reader to skim the warnings, and
/// that must not happen to "this drops a slot something is running on".
/// </remarks>
public enum ImpactSeverity
{
    Note = 1,
    Caution = 2,
    Blocking = 3
}

/// <summary>
/// What happens to one level — a slot, or the foundation — when this version comes into force. The foundation is only
/// ever unchanged, created or reconfigured. The other values apply only to a slot.
/// </summary>
public enum LevelConsequence
{
    /// <summary>Declared the same way by both versions. Nothing will change here.</summary>
    Unchanged = 1,

    /// <summary>Declared by this version and by nothing before it. It will be built.</summary>
    Created = 2,

    /// <summary>Declared by both, differently. What is running will no longer match what is asked for.</summary>
    Reconfigured = 3,

    /// <summary>
    /// Running, and this version does not declare it. It keeps running with nothing describing it.
    /// </summary>
    Undeclared = 4,

    /// <summary>
    /// Declared as before, except for the slots it depends on. Nothing is rebuilt. Only the order in which it is rolled
    /// out changes.
    /// </summary>
    Reordered = 5,

    /// <summary>
    /// Declared by the version in force and not by this one. Allowed only once the slot is draining and
    /// empty, so the review says which of those is still missing.
    /// </summary>
    Dropped = 6
}

/// <param name="Area">
/// The builder step that this finding belongs to, by that step's own key. The review can then link the finding back to
/// the screen where it is fixed, instead of describing where to go.
/// </param>
/// <param name="AlsoInForce">
/// Whether the version in force has this finding too. It is then an existing fact, not something that publishing
/// brings. Never true for a blocking finding, because publishing refuses that whatever was there before.
/// </param>
public sealed record ImpactFinding(
    string Area,
    ImpactSeverity Severity,
    string Headline,
    string Detail,
    bool AlsoInForce = false);

public sealed record SlotImpactModel(
    string SlotName,
    LevelConsequence Consequence,
    string Detail,
    bool IsRealised);

/// <summary>What happens to the foundation when this version comes into force.</summary>
/// <param name="IsRealised">Whether something built it, so a preview has state to plan against.</param>
public sealed record FoundationImpactModel(LevelConsequence Consequence, string Detail, bool IsRealised);

/// <summary>A level that a preview of the draft plans: a built level whose build the draft changes.</summary>
/// <param name="SlotName">The slot; null for the foundation.</param>
public sealed record PreviewLevelModel(InstanceType Level, string? SlotName);

/// <summary>The draft's newest preview.</summary>
/// <param name="IsCurrent">
/// Whether it says what publishing the draft as it is now would do: it was made from the draft, the draft has not
/// changed since, and it is not stale.
/// </param>
/// <param name="IsPlanning">Whether it is still planning. The draft cannot be changed while it plans (ADR012).</param>
/// <param name="StaleSince">
/// When the environment was applied, torn down or rebuilt after the preview started to plan, so it planned against
/// what no longer stands; null while it is not stale. A stale preview is never the plan a publish runs.
/// </param>
/// <param name="StaleReason">What changed, in a sentence; null while it is not stale.</param>
public sealed record DraftPreviewModel(
    Guid WorkflowId,
    bool IsCurrent,
    bool IsPlanning,
    DateTimeOffset? StaleSince = null,
    string? StaleReason = null);

/// <param name="ComparedToVersionTag">
/// The version that this is compared to: the version in force. Null for the first version of an environment, where
/// every declaration is new and there is nothing to compare against.
/// </param>
/// <param name="Foundation">What happens to the foundation.</param>
/// <param name="PreviewLevels">The levels a preview of this draft plans; empty where it can plan none.</param>
/// <param name="PreviewRefusal">Why a preview of this version can plan nothing; null where it can.</param>
/// <param name="Preview">The draft's newest preview; null where it has none.</param>
/// <param name="Rebuild">
/// Where the environment is torn down, what Publish and rebuild would build with this draft; null where the
/// environment is not torn down. Publishing alone builds nothing there.
/// </param>
public sealed record EnvironmentImpactModel(
    Guid EnvironmentId,
    Guid VersionId,
    string VersionTag,
    Guid? ComparedToVersionId,
    string? ComparedToVersionTag,
    bool HasChanges,
    IReadOnlyList<ImpactFinding> Findings,
    IReadOnlyList<SlotImpactModel> Slots,
    FoundationImpactModel Foundation,
    IReadOnlyList<PreviewLevelModel> PreviewLevels,
    string? PreviewRefusal,
    DraftPreviewModel? Preview,
    EnvironmentRebuildModel? Rebuild = null);

/// <summary>
/// What publishing this version would change, worked out from the declarations alone.
/// </summary>
/// <remarks>
/// <b>No cloud, no credentials, no state lock.</b> This is the difference between two declarations and the
/// realisations that exist for them. The database answers it in a few milliseconds, so it can run on every draft save
/// and be on screen before the author has finished reading the review. What terraform would do is a different and much
/// more expensive question, and the builder asks it only on demand.
/// <para>
/// It is not meant to replace a plan. It can say that a slot will be reconfigured, but not what that costs, because
/// only the module knows whether changing a dimension replaces a cluster or relabels one. It is good at the type of
/// mistake that a plan reports too late and too quietly: a slot dropped without notice, an output that nothing
/// produces any more, a mistyped dimension that splits off a second landing zone.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record AnalyseEnvironmentVersionImpactQuery(Guid EnvironmentId, Guid VersionId)
    : IQuery<AnalyseEnvironmentVersionImpactQuery, EnvironmentImpactModel>;

internal sealed class AnalyseEnvironmentVersionImpactQueryHandler(
    IEnvironmentReader environments,
    IEnvironmentInstanceReader instances,
    IWorkloadInstanceReader workloadInstances,
    IBlueprintReader blueprints,
    IWorkflowReader workflows,
    IOwnershipGuard ownership)
    : IRequestHandler<AnalyseEnvironmentVersionImpactQuery, ValueTask<EnvironmentImpactModel>>
{
    /// <summary>
    /// The builder step keys that a finding links back to. They belong to the builder page and must match it.
    /// </summary>
    private const string BlueprintArea = "blueprint";
    private const string HostingArea = "hosting";
    private const string SlotsArea = "slots";
    private const string OutputsArea = "outputs";

    public async ValueTask<EnvironmentImpactModel> Handle(
        AnalyseEnvironmentVersionImpactQuery request,
        CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            environments, ownership, request.EnvironmentId, cancellationToken);

        var version = environment.Versions.FirstOrDefault(candidate => candidate.Id == request.VersionId)
            ?? throw new NotFoundException("Environment Version", request.VersionId);

        // What it would replace. Not simply the newest published one: which version is in force is a
        // domain decision, and an archived environment has none.
        var inForce = environment.EffectiveVersion is { } effective && effective.Id != version.Id
            ? effective
            : null;

        var realised = await instances.GetForEnvironmentAsync(environment.Id, cancellationToken);

        // What still stands in each slot this version would drop — the half of dropping a slot the
        // aggregate cannot see, and what the publish itself will refuse on.
        var occupiedDropped = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var dropped in inForce?.Slots.Where(slot => version.FindSlot(slot.Name) is null) ?? [])
        {
            occupiedDropped[dropped.Name] = (await SlotDrainPlanning.OccupantsAsync(
                workloadInstances, environment.Id, dropped.Name, cancellationToken)).Count;
        }

        var findings = new List<ImpactFinding>();
        var slots = Slots(version, inForce, realised, occupiedDropped, findings);

        Blueprint(version, inForce, findings);
        Hosting(version, inForce, findings);
        Outputs(version, inForce, findings);
        await ReadersAsync(environment.Name.ToString(), environment.Id, version, findings, cancellationToken);
        Landing(version, findings);

        // What the version in force says of itself by the same rules: a finding it shares is no news of this publish.
        List<ImpactFinding> standing = [];

        if (inForce is not null)
        {
            await ReadersAsync(environment.Name.ToString(), environment.Id, inForce, standing, cancellationToken);
            Landing(inForce, standing);
        }

        var foundation = await instances.GetFoundationAsync(environment.Id, cancellationToken);
        var previewed = await PreviewLevelResolver.ResolveAsync(environment, version, instances, blueprints, cancellationToken);
        var preview = version.Status == VersionStatus.Draft
            ? await DraftPreviewReader.NewestAsync(workflows, environment, version, cancellationToken)
            : null;
        var stale = preview is null
            ? null
            : await DraftPreviewReader.StalenessAsync(preview, instances, environment, cancellationToken);

        var rebuild = version.Status == VersionStatus.Draft ? Rebuild(environment, version, foundation, realised) : null;

        if (rebuild is not null)
        {
            findings.Add(new ImpactFinding(
                SlotsArea, ImpactSeverity.Caution, "The environment is torn down", EnvironmentRebuild.PublishDetail(rebuild.SlotNames)));
        }

        return new EnvironmentImpactModel(
            environment.Id,
            version.Id,
            version.VersionTag,
            inForce?.Id,
            inForce?.VersionTag,
            // Content hash rather than a finding count: the domain already decides what "the same version"
            // means, and a second answer here could disagree with it.
            HasChanges: inForce is null || !string.Equals(
                version.ContentHash, inForce.ContentHash, StringComparison.Ordinal),
            [
                .. findings.Select(finding => finding.Severity != ImpactSeverity.Blocking && standing.Contains(finding)
                    ? finding with { AlsoInForce = true }
                    : finding)
            ],
            slots,
            Foundation(version, inForce, foundation),
            [
                .. previewed.Levels.Select(level => new PreviewLevelModel(
                    level.Level, level.Level == InstanceType.Foundation ? null : level.SlotName))
            ],
            previewed.Refusal,
            preview is null
                ? null
                : new DraftPreviewModel(
                    preview.Id, preview.IsCurrentFor(version.Id, version.ContentHash) && stale is null, preview.IsRunning,
                    stale?.Since, stale?.Reason),
            rebuild);
    }

    /// <summary>
    /// What Publish and rebuild would build with <paramref name="version"/>, where the environment is torn down. Null
    /// where it is not.
    /// </summary>
    private static EnvironmentRebuildModel? Rebuild(
        Environment environment, EnvironmentVersion version, FoundationInstance? foundation, IReadOnlyList<SlotInstance> slots)
    {
        if (!EnvironmentRebuild.IsTornDown(foundation?.Lifecycle))
            return null;

        var names = EnvironmentRebuild.SlotsOf(
            slots.Select(slot => (slot.SlotName, slot.Lifecycle)), version.Slots.Select(slot => slot.Name));

        return new EnvironmentRebuildModel(
            names,
            foundation!.Deployments.LastOrDefault()?.EndedAt,
            EnvironmentRebuild.Refusal(
                environment.Name.ToString(), environment.Status == EnvironmentStatus.Archived, version.VersionTag, names));
    }

    /// <summary>
    /// What happens to the foundation, and why. It is built again when what it is built from changes. A published
    /// version's provision uses the same rule to decide whether it skips an existing foundation.
    /// </summary>
    private static FoundationImpactModel Foundation(
        EnvironmentVersion version, EnvironmentVersion? inForce, FoundationInstance? foundation)
    {
        var isRealised = foundation?.Deployment is not null;

        // Nothing stands to be built again or left alone, so what the declarations say would mislead.
        if (inForce is not null && EnvironmentRebuild.IsTornDown(foundation?.Lifecycle))
        {
            return new FoundationImpactModel(
                LevelConsequence.Unchanged, "Torn down: nothing stands. Publish and rebuild builds it from this version.",
                isRealised);
        }

        if (inForce is null)
            return new FoundationImpactModel(LevelConsequence.Created, "Built for the first time.", isRealised);

        if (string.Equals(inForce.FoundationBuildSignature(), version.FoundationBuildSignature(), StringComparison.Ordinal))
        {
            return new FoundationImpactModel(
                LevelConsequence.Unchanged, "Built from the same blueprint version, targets and values.", isRealised);
        }

        List<string> reasons = [];

        if (!Same(inForce.BlueprintVersionRef, version.BlueprintVersionRef))
            reasons.Add("its blueprint version changes");

        if (!inForce.Targets.Select(target => target.Signature).Order(StringComparer.Ordinal)
                .SequenceEqual(version.Targets.Select(target => target.Signature).Order(StringComparer.Ordinal), StringComparer.Ordinal))
            reasons.Add("its targets change");

        if (ValuesSetDifferently(version, inForce) is { Count: > 0 } values)
            reasons.Add($"{Join(values)} {(values.Count == 1 ? "is" : "are")} set differently");

        return new FoundationImpactModel(
            LevelConsequence.Reconfigured,
            $"Built again: {string.Join("; ", reasons)}. Every slot stands on it.",
            isRealised);
    }

    /// <summary>
    /// What happens to each slot, and the findings about slots that refuse publishing: a slot dropped without being
    /// drained, or dropped before it is empty.
    /// </summary>
    /// <remarks>
    /// Each slot's row says what happens to it: created, reconfigured, restated or orphaned. No finding says it again,
    /// because a warning per change would hide the ones that need action, and the preview beside each row says what the
    /// change costs.
    /// <para>
    /// The rows are the union of three sets, not two. A slot may be declared by the new version, by the old one, or by
    /// neither while it still runs. The last case is the one that matters. A slot that an earlier publish already
    /// orphaned stays orphaned, and a diff of the two declarations alone would never mention it.
    /// </para>
    /// </remarks>
    private static IReadOnlyList<SlotImpactModel> Slots(
        EnvironmentVersion version,
        EnvironmentVersion? inForce,
        IReadOnlyList<SlotInstance> realised,
        IReadOnlyDictionary<string, int> occupiedDropped,
        List<ImpactFinding> findings)
    {
        // Terminated slots are gone rather than orphaned; a version that no longer declares one is
        // agreeing with what already happened.
        var standing = realised
            .Where(instance => instance.Lifecycle is not InstanceLifecycle.TornDown)
            .ToDictionary(instance => instance.SlotName, StringComparer.Ordinal);

        var names = version.Slots.Select(slot => slot.Name)
            .Concat(inForce?.Slots.Select(slot => slot.Name) ?? [])
            .Concat(standing.Keys)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        var slots = new List<SlotImpactModel>();
        var undrained = new List<string>();
        var stillOccupied = new List<string>();

        var tornDown = realised
            .Where(instance => instance.Lifecycle is InstanceLifecycle.TornDown)
            .Select(instance => instance.SlotName)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var name in names)
        {
            var declared = version.FindSlot(name);
            var before = inForce?.FindSlot(name);
            var isRealised = standing.ContainsKey(name);

            if (declared is null && before is not null)
            {
                // Dropped by this version. Refused unless its instance drains or is gone and nothing stands in
                // it — both checked at publish, and both said here first.
                var occupants = occupiedDropped.GetValueOrDefault(name);
                var drained = !standing.TryGetValue(name, out var instance)
                              || instance.State == SlotStatus.Draining
                              || instance.Lifecycle == InstanceLifecycle.TearingDown;

                if (!drained)
                    undrained.Add(name);
                else if (occupants > 0)
                    stillOccupied.Add(name);

                slots.Add(new SlotImpactModel(
                    name, LevelConsequence.Dropped,
                    !drained
                        ? "Dropped, and it has not been drained. Drain it first."
                        : occupants > 0
                            ? $"Dropped while {occupants} instance{(occupants == 1 ? "" : "s")} still "
                              + $"stand{(occupants == 1 ? "s" : "")} in it. Its drain plan says what is left."
                            : isRealised
                                ? "Drained and empty, so it stops being declared. Its realisation is torn "
                                  + "down separately."
                                : "Drained and empty, so it stops being declared.",
                    isRealised));
                continue;
            }

            if (declared is null)
            {
                if (!isRealised)
                {
                    // Declared by the old version, never realised, and dropped by this one. Nothing
                    // happens, so it is not worth a row.
                    continue;
                }

                slots.Add(new SlotImpactModel(
                    name, LevelConsequence.Undeclared,
                    "Running, and this version does not declare it. It keeps running with nothing "
                    + "describing it, and nothing new will be placed there.",
                    IsRealised: true));
                continue;
            }

            if (before is null)
            {
                slots.Add(new SlotImpactModel(
                    name, LevelConsequence.Created,
                    isRealised
                        ? "Declared here for the first time, and already realised. Its next provision will "
                          + "build it to this declaration."
                        : "Declared here for the first time. It will be built when this version is "
                          + "published.",
                    isRealised));
                continue;
            }

            // The signature is what the domain already uses to decide whether two slots are the same
            // declaration, so this is the aggregate's own answer rather than a field-by-field one that
            // could disagree with it.
            if (string.Equals(declared.ContentSignature(), before.ContentSignature(), StringComparison.Ordinal))
            {
                slots.Add(new SlotImpactModel(
                    name, LevelConsequence.Unchanged, "Declared exactly as before.", isRealised));
                continue;
            }

            // Only what it depends on differs: a rollout order, which rebuilds nothing.
            if (string.Equals(
                    declared.DependingOn(before.DependsOn).ContentSignature(),
                    before.ContentSignature(),
                    StringComparison.Ordinal))
            {
                slots.Add(new SlotImpactModel(
                    name, LevelConsequence.Reordered,
                    Restatement(before, declared),
                    isRealised));
                continue;
            }

            slots.Add(new SlotImpactModel(
                name, LevelConsequence.Reconfigured,
                isRealised
                    ? "Declared differently. What is running here will no longer match what is asked "
                      + "for until it is built again."
                    : tornDown.Contains(name)
                        ? "Declared differently. It was torn down, so nothing is running to change."
                        : "Declared differently. It has never been built, so nothing is running to change.",
                isRealised));
        }

        if (undrained.Count > 0)
        {
            findings.Add(new ImpactFinding(
                SlotsArea, ImpactSeverity.Blocking,
                undrained.Count == 1
                    ? $"'{undrained[0]}' is dropped without being drained"
                    : $"{undrained.Count} slots are dropped without being drained",
                $"{Join(undrained)} {(undrained.Count == 1 ? "is" : "are")} not draining. A slot is removed in "
                + "two acts: drain it — which reports what stands there and what moving it takes — and drop it "
                + "once it is empty."));
        }

        if (stillOccupied.Count > 0)
        {
            findings.Add(new ImpactFinding(
                SlotsArea, ImpactSeverity.Blocking,
                stillOccupied.Count == 1
                    ? $"'{stillOccupied[0]}' is draining and not yet empty"
                    : $"{stillOccupied.Count} draining slots are not yet empty",
                $"Something still stands in {Join(stillOccupied)}. Each slot's drain plan names what is "
                + "left and whose decision it waits on."));
        }

        return slots;
    }

    private static string Restatement(SlotDefinition before, SlotDefinition after)
    {
        var parts = new List<string>();

        if (!before.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(after.DependsOn.Order(StringComparer.Ordinal)))
        {
            parts.Add(after.DependsOn.Count == 0
                ? "Depends on no slot now: it goes with the first."
                : $"Now depends on {string.Join(", ", after.DependsOn)}.");
        }

        return string.Join(' ', parts);
    }

    private static void Blueprint(
        EnvironmentVersion version, EnvironmentVersion? inForce, List<ImpactFinding> findings)
    {
        if (inForce is null)
        {
            findings.Add(new ImpactFinding(
                BlueprintArea, ImpactSeverity.Note,
                "This is the first version",
                "There is nothing to compare it against. Publishing it builds the foundation and every slot on top of it."));
            return;
        }

        if (Same(inForce.BlueprintVersionRef, version.BlueprintVersionRef))
            return;

        findings.Add(new ImpactFinding(
            BlueprintArea, ImpactSeverity.Caution,
            "The environment moves to a different blueprint version",
            "The foundation and every slot are rebuilt against the new blueprint version on their next provision, and "
            + "the slots share one landing zone — so this is a change to all of them at once rather than to "
            + "one. The execution targets it generates follow what the new version builds."));
    }

    private static void Hosting(
        EnvironmentVersion version, EnvironmentVersion? inForce, List<ImpactFinding> findings)
    {
        if (inForce is null)
            return;

        // Blocking. What was built through a key lives in the account it pointed at, and the state describing it with
        // it: work against another target would read state for infrastructure that is not there and build it again.
        var moved = version.Targets
            .Where(target => inForce.Targets.FirstOrDefault(before => before.Key == target.Key) is { } before
                             && !Same(before.TargetRef, target.TargetRef))
            .Select(target => target.Key.ToString())
            .ToList();

        if (moved.Count > 0)
        {
            findings.Add(new ImpactFinding(
                HostingArea, ImpactSeverity.Blocking,
                $"This version points {Join(moved)} at another execution target",
                "What is already built lives in the account the version in force names, and the state describing it "
                + "does not move with this change. A slot's binding keeps each key on the target it was realised with, "
                + "so the next provision would refuse to move it. Realise a new environment there instead."));
        }

        if (inForce.AllowsCrossTargetSlots && !version.AllowsCrossTargetSlots)
        {
            var strays = version.Slots
                .Where(slot => slot.Targets.Count > 0)
                .Select(slot => slot.Name)
                .ToList();

            if (strays.Count > 0)
            {
                findings.Add(new ImpactFinding(
                    HostingArea, ImpactSeverity.Blocking,
                    "Slots name their own targets, and this version no longer allows it",
                    $"{Join(strays)} name targets of their own."));
            }
        }
    }

    private static void Outputs(
        EnvironmentVersion version, EnvironmentVersion? inForce, List<ImpactFinding> findings)
    {
        if (inForce is null)
            return;

        var before = inForce.DeclaredOutputNames;
        var after = version.DeclaredOutputNames;

        var removed = before.Except(after, StringComparer.Ordinal).ToList();
        var added = after.Except(before, StringComparer.Ordinal).ToList();

        var changed = after.Intersect(before, StringComparer.Ordinal)
            .Where(name => !string.Equals(
                version.FindOutput(name, null)?.Json,
                inForce.FindOutput(name, null)?.Json,
                StringComparison.Ordinal))
            .ToList();

        if (removed.Count > 0)
        {
            // Caution rather than blocking: a reader this would strand is named, and blocks, among the readers
            // below. Saying "something may break" as a refusal would block publishes that break nothing.
            findings.Add(new ImpactFinding(
                OutputsArea, ImpactSeverity.Caution,
                removed.Count == 1
                    ? $"'{removed[0]}' is no longer published"
                    : $"{removed.Count} outputs are no longer published",
                $"Anything reading environment.outputs.{removed[0]} — and any other of {Join(removed)} — "
                + "resolves to nothing after this. A blueprint that needs one fails at plan time rather "
                + "than at deploy time, which is the good half of this; the bad half is that it fails "
                + "for whoever deploys next rather than for whoever published."));
        }

        if (changed.Count > 0)
        {
            findings.Add(new ImpactFinding(
                OutputsArea, ImpactSeverity.Caution,
                changed.Count == 1
                    ? $"'{changed[0]}' publishes a different value"
                    : $"{changed.Count} outputs publish different values",
                $"{Join(changed)} resolve differently after this, for everything already deployed here "
                + "as well as for what comes next."));
        }

        if (added.Count > 0)
        {
            findings.Add(new ImpactFinding(
                OutputsArea, ImpactSeverity.Note,
                added.Count == 1 ? $"'{added[0]}' is newly published" : $"{added.Count} outputs are new",
                $"{Join(added)} become resolvable here."));
        }
    }

    /// <summary>
    /// Checks what is placed here against the blueprint version that this version is built from. It reports which
    /// readers the version would strand, and which readers each output fallback still serves (ADR014).
    /// </summary>
    /// <remarks>
    /// The readers are the blueprint versions that placements here pin, because a deploy reads with those. A stranded
    /// reader is blocking, because publishing refuses it. A fallback that no reader needs gets a note that says a later
    /// landing-zone version may drop it.
    /// </remarks>
    private async ValueTask ReadersAsync(
        string environmentName,
        Guid environmentId,
        EnvironmentVersion version,
        List<ImpactFinding> findings,
        CancellationToken ct)
    {
        var environmentBlueprintVersion = await EnvironmentHandlers.BlueprintVersionAsync(version, blueprints, ct);

        var standing = (await workloadInstances.GetByEnvironmentAsync(environmentId, ct))
            .Where(instance => instance.Lifecycle != InstanceLifecycle.TornDown
                               && version.FindSlot(instance.SlotName) is not null)
            .GroupBy(instance => instance.Desired.BlueprintVersionRef.Id)
            .ToList();

        var readers = new List<(string Name, WorkloadBlueprintVersion Version)>();

        foreach (var group in standing)
        {
            if (await blueprints.GetVersionByIdAsync<WorkloadBlueprintVersion>(group.Key, ct) is not { } reader
                || await blueprints.GetAsync(reader.BlueprintId, ct) is not { } readerBlueprint)
            {
                continue;
            }

            var name = $"'{readerBlueprint.Name}@{reader.VersionTag}'";
            readers.Add((name, reader));

            foreach (var problem in EnvironmentFit.Problems(new EnvironmentFit.Placement(
                         name, reader, environmentName, version, environmentBlueprintVersion,
                         [.. group.Select(instance => instance.SlotName).Distinct(StringComparer.Ordinal)])))
            {
                findings.Add(new ImpactFinding(
                    OutputsArea, ImpactSeverity.Blocking, $"{name} would be stranded", problem));
            }
        }

        if (environmentBlueprintVersion is not { } built)
            return;

        var published = built.Version.PublishedOutputs.Select(output => output.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var fallback in built.Version.OutputFallbacks)
        {
            // Declared by the environment, the name is answered before the fallback is ever read.
            if (published.Contains(fallback.Name) || version.FindOutput(fallback.Name) is not null)
                continue;

            var served = readers
                .Where(reader => reader.Version.EnvironmentOutputNames()
                    .Contains(fallback.Name, StringComparer.Ordinal))
                .Select(reader => reader.Name)
                .ToList();

            findings.Add(new ImpactFinding(
                OutputsArea, ImpactSeverity.Note,
                served.Count == 0
                    ? $"The fallback for '{fallback.Name}' serves nothing here"
                    : $"The fallback for '{fallback.Name}' still serves {served.Count} reader{(served.Count == 1 ? "" : "s")}",
                served.Count == 0
                    ? $"Nothing placed here reads environment.outputs.{fallback.Name}. Once no environment needs it, a "
                      + $"later version of '{built.Name}' can drop the fallback."
                    : $"{string.Join(", ", served)} still read{(served.Count == 1 ? "s" : "")} "
                      + $"environment.outputs.{fallback.Name}, answered by {fallback.Written}."));
        }
    }

    /// <summary>The input values set differently from the version in force, by name.</summary>
    private static IReadOnlyList<string> ValuesSetDifferently(EnvironmentVersion version, EnvironmentVersion inForce)
    {
        // By expression, whose case is part of it: a literal "eu-west-1" and a reference that resolves to "eu-west-1"
        // are the same value today and different declarations, and only the second follows what it points at.
        var before = inForce.InputValues.ToDictionary(value => value.Name, value => value.Expression, StringComparer.Ordinal);
        var after = version.InputValues.ToDictionary(value => value.Name, value => value.Expression, StringComparer.Ordinal);

        return
        [
            .. before.Keys.Union(after.Keys, StringComparer.Ordinal)
                .Where(name => !Equals(before.GetValueOrDefault(name), after.GetValueOrDefault(name)))
                .Order(StringComparer.Ordinal)
        ];
    }

    /// <summary>
    /// Whether the slots fork into more landing zones than a reader would expect.
    /// </summary>
    /// <remarks>
    /// It exists for a mistyped dimension. Two slots that should share a cluster but differ in one character resolve to
    /// two foundations. Nothing refuses that, and nobody notices until the bill comes. The aggregate already computes
    /// the grouping. This only reports it where the slots are written.
    /// </remarks>
    private static void Landing(EnvironmentVersion version, List<ImpactFinding> findings)
    {
        var groupings = version.GroupSlotsByFoundation();

        if (groupings.Count < 2)
            return;

        findings.Add(new ImpactFinding(
            SlotsArea, ImpactSeverity.Caution,
            $"These slots resolve to {groupings.Count} separate landing zones",
            "Two slots share a landing zone when they reach the same targets and tell the "
            + "foundation the same things about themselves. "
            + string.Join("; ", groupings.Select(grouping => Join(grouping.SlotNames)))
            + ". A dimension differing by one character is how this happens by accident, and each "
            + "landing zone is a real cluster."));
    }

    private static bool Same(EntityRef left, EntityRef right) =>
        string.Equals(left.ToString(), right.ToString(), StringComparison.Ordinal);

    /// <summary>Names as a reader would say them, so a finding is a sentence rather than a list.</summary>
    private static string Join(IReadOnlyList<string> names) => names switch
    {
        [] => "nothing",
        [var only] => $"'{only}'",
        _ =>
            $"{string.Join(", ", names.Take(names.Count - 1).Select(name => $"'{name}'"))} "
            + $"and '{names[^1]}'"
    };
}
