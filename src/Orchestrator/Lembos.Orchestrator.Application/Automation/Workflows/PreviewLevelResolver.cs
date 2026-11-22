using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>One built level a preview of a draft plans.</summary>
/// <param name="SlotName">The slot. For the foundation, the slot whose targets and values it plans with.</param>
internal sealed record PreviewedLevel(InstanceType Level, string SlotName, EntityRef Instance, BlueprintToolType Tool);

/// <summary>
/// What a preview of a draft plans: each built level whose build the draft changes, or why it can plan none.
/// </summary>
/// <param name="Refusal">Why no preview can be made. Null where there are levels to plan.</param>
internal sealed record PreviewedLevels(IReadOnlyList<PreviewedLevel> Levels, EntityRef? BlueprintVersionRef, string? Refusal);

/// <summary>
/// Which levels a preview of a draft plans (ADR012). The preview's request and the publish sheet's impact both use this
/// one rule, so the sheet never offers a preview that the request would refuse.
/// </summary>
/// <remarks>
/// <b>Only what the draft changes, and only what is built.</b> A level whose build the draft leaves as it is would plan
/// what stands. A level never built has no state to compare with, so its plan would say that everything is created,
/// which the impact analysis already says. Both are left out, and so is a slot being emptied. The levels are judged by
/// the rule that a published version's provision uses to pass over what stands.
/// </remarks>
internal static class PreviewLevelResolver
{
    public static async ValueTask<PreviewedLevels> ResolveAsync(
        Environment environment,
        EnvironmentVersion version,
        IEnvironmentInstanceReader instances,
        IBlueprintReader blueprints,
        CancellationToken ct)
    {
        if (version.Status != VersionStatus.Draft)
        {
            return Refused(
                $"Version '{version.VersionTag}' is {version.Status}. A preview asks what a draft would change; what a "
                + "published version changes is its provision's.");
        }

        var blueprintVersionRef = version.BlueprintVersionRef;

        if (await blueprints.GetVersionByIdAsync(blueprintVersionRef.Id, ct) is not { } blueprintVersion)
            return Refused($"Blueprint version {blueprintVersionRef.Id} does not exist, so there is no plan to make.");

        if (!blueprintVersion.IsRunnable)
        {
            return Refused(
                $"Blueprint version '{blueprintVersion.VersionTag}' cannot be planned: it is "
                + $"{blueprintVersion.Status} and its source is {blueprintVersion.AvailabilityStatus}.");
        }

        var built = (await instances.GetForEnvironmentAsync(environment.Id, ct))
            .Where(slot => slot.Lifecycle is not (InstanceLifecycle.Terminating or InstanceLifecycle.Terminated)
                           && slot.State != SlotState.Draining)
            .ToDictionary(slot => slot.SlotName, StringComparer.Ordinal);

        // The draft's slots that stand, in the order they depend on one another: the first gives the foundation its
        // targets and values, as a published version's provision does.
        var slots = SlotOrder.Rounds(version.Slots
                .Where(slot => built.ContainsKey(slot.Name))
                .Select(slot => new OrderedSlot(slot.Name, slot.DependsOn)))
            .SelectMany(round => round)
            .Select(name => (Declared: version.FindSlot(name)!, Instance: built[name]))
            .ToList();

        List<PreviewedLevel> levels = [];

        if (slots.Count > 0
            && await instances.GetFoundationAsync(environment.Id, ct) is { Deployment: not null } foundation
            && !EnvironmentLevelRecorder.FoundationStands(environment, version, foundation))
        {
            levels.Add(new PreviewedLevel(
                InstanceType.Foundation, slots[0].Declared.Name, foundation.ToRef(), BlueprintToolResolver.TypeOf(blueprintVersion)));
        }

        if (blueprintVersion is EnvironmentBlueprintVersion { HasSlotLevel: true })
        {
            levels.AddRange(slots
                .Where(slot => slot.Instance.Deployment is not null
                               && !EnvironmentLevelRecorder.SlotStands(environment, version, slot.Declared, slot.Instance))
                .Select(slot => new PreviewedLevel(
                    InstanceType.Slot, slot.Declared.Name, slot.Instance.ToRef(),
                    BlueprintToolResolver.TypeOf(blueprintVersion, slotLevel: true))));
        }

        return levels.Count == 0
            ? Refused(
                $"Version '{version.VersionTag}' changes nothing that is built, so there is nothing to plan. What it would "
                + "add is in the impact analysis.")
            : new PreviewedLevels(levels, blueprintVersionRef, Refusal: null);
    }

    private static PreviewedLevels Refused(string why) => new([], BlueprintVersionRef: null, why);
}
