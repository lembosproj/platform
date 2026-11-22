using System.Text.Json;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// What an environment's level leaves once it is built: the outputs that work on its slots reads, what each slot now
/// stands as, and the execution targets the level generates (ADR011).
/// </summary>
internal static class EnvironmentLevelRecorder
{
    /// <summary>
    /// Whether what stands at the foundation is what <paramref name="version"/> asks for. That is, it was last built
    /// for the same declaration.
    /// </summary>
    /// <remarks>
    /// Judged by what stands on the foundation's own instance, because the foundation is shared. A slot realised after
    /// the foundation was built for this same declaration must not build it again.
    /// </remarks>
    internal static bool FoundationStands(Environment environment, EnvironmentVersion version, FoundationInstance foundation) =>
        foundation.Deployment is { EnvironmentVersionRef: { } built }
        && environment.FindVersion(built.Id)?.FoundationBuildSignature() == version.FoundationBuildSignature();

    /// <summary>
    /// Whether what stands at a slot's own level is what <paramref name="version"/> asks of <paramref name="slot"/>: it
    /// was built from a declaration of the slot with the same build signature.
    /// </summary>
    internal static bool SlotStands(
        Environment environment, EnvironmentVersion version, SlotDefinition slot, SlotInstance instance) =>
        instance.Deployment is { EnvironmentVersionRef: { } built }
        && environment.FindVersion(built.Id) is { } builtVersion
        && builtVersion.FindSlot(slot.Name) is { } builtSlot
        && builtVersion.SlotBuildSignature(builtSlot) == version.SlotBuildSignature(slot);

    /// <summary>
    /// Gives a slot what the standing foundation produced, where it does not already have it.
    /// </summary>
    /// <remarks>
    /// A foundation publishes to every slot when it is built, and to nothing after. A slot that was not there to
    /// receive the outputs would plan its slot level without <c>environment.outputs.cluster_name</c>. Such a slot was
    /// recreated after a teardown emptied it, or declared after the foundation was built. Only the names the slot is
    /// missing are given. What it has came from the same foundation or from its slot level, and either is at least as
    /// current.
    /// </remarks>
    internal static void CarryFoundationOutputs(
        SlotInstance slot,
        FoundationInstance foundation,
        IEnvironmentInstanceRepository instances,
        Guid? actorId)
    {
        if (foundation.Deployment is not { } standing)
            return;

        var missing = OutputsOf(standing.Outputs, standing.SensitiveOutputNames ?? [])
            .Where(output => !slot.RealizationOutputs.Any(existing =>
                string.Equals(existing.Name, output.Name, StringComparison.Ordinal)))
            .ToList();

        if (missing.Count == 0)
            return;

        slot.RecordRealizationOutputs([.. slot.RealizationOutputs, .. missing], actorId);
        instances.Update(slot);
    }

    /// <summary>
    /// Records what a group built at <paramref name="level"/> of an environment, for the version it was pinned to.
    /// </summary>
    /// <remarks>
    /// <b>A foundation publishes to every slot on it, and a slot's level publishes to its own slot.</b> Neither
    /// publishes to a slot being torn down, which is being emptied rather than filled. The values are merged onto what
    /// the slot has, because a slot's outputs come from two levels. When both levels have a name, this build wins,
    /// since it has just measured the value.
    /// <para>
    /// A slot is built once its own level is built. Where the blueprint has no slot level, it is built once the
    /// foundation is. A slot that the version no longer declares was not built by it, so it receives the values and
    /// nothing else.
    /// </para>
    /// </remarks>
    /// <param name="slotName">
    /// The slot the group worked in. For a foundation, it is the slot whose targets and values the group used.
    /// </param>
    /// <param name="outputs">What the level published, as one JSON object. Null where it published nothing.</param>
    internal static async ValueTask RecordBuiltAsync(
        EnvironmentLevel level,
        EntityRef environmentRef,
        string slotName,
        EntityRef environmentVersionRef,
        string? outputs,
        IReadOnlyList<string> sensitive,
        IEnvironmentRepository environments,
        IEnvironmentInstanceRepository instances,
        IBlueprintReader blueprints,
        IExecutionTargetRepository targets,
        Guid? actorId,
        CancellationToken ct)
    {
        var environment = await environments.GetAsync(environmentRef.Id, ct)
            ?? throw new NotFoundException("Environment", environmentRef.Id);

        var version = environment.FindVersion(environmentVersionRef.Id)
            ?? throw new OrchestratorDomainException(
                $"'{environment.Name}' has no version {environmentVersionRef.Id}, so nothing says what was built.");

        var blueprint = await blueprints.GetVersionByIdAsync<EnvironmentBlueprintVersion>(version.BlueprintVersionRef.Id, ct);

        var now = DateTimeOffset.UtcNow;

        if (level == EnvironmentLevel.Foundation && await instances.GetFoundationAsync(environment.Id, ct) is { } foundation)
        {
            var built = EnvironmentObservedState.FoundationBuilt(version, foundation.Desired);

            if (foundation.Observed != built)
            {
                foundation.RecordObservedState(built, now, actorId);
                instances.Update(foundation);
            }
        }

        IReadOnlyList<SlotInstance> recipients = level == EnvironmentLevel.Foundation
            ? (await instances.GetForEnvironmentAsync(environment.Id, ct))
                .Where(slot => slot.Lifecycle is not (InstanceLifecycle.Terminating or InstanceLifecycle.Terminated))
                .ToList()
            : await instances.GetForSlotAsync(environment.Id, slotName, ct) is { } own ? [own] : [];

        var produced = OutputsOf(outputs, sensitive);

        foreach (var slot in recipients)
        {
            Publish(slot, produced, instances, actorId);

            if (version.FindSlot(slot.SlotName) is not { } declared)
                continue;

            if (level == EnvironmentLevel.Slot || blueprint is not { HasSlotLevel: true })
            {
                slot.RecordObservedState(EnvironmentObservedState.SlotBuilt(version, declared, slot.Desired), now, actorId);
                instances.Update(slot);
            }

            await GeneratedTargetResolver.MaterialiseAsync(
                environment, version, declared, slot, level, blueprints, targets, instances, actorId, ct);
        }
    }

    private static void Publish(
        SlotInstance slot,
        IReadOnlyList<EnvironmentOutput> produced,
        IEnvironmentInstanceRepository instances,
        Guid? actorId)
    {
        if (produced.Count == 0)
            return;

        var merged = slot.RealizationOutputs.ToDictionary(output => output.Name, StringComparer.Ordinal);

        foreach (var output in produced)
            merged[output.Name] = output;

        slot.RecordRealizationOutputs(merged.Values, actorId);
        instances.Update(slot);
    }

    /// <summary>A level's outputs, one per name, as <c>environment.outputs.{name}</c> reads them.</summary>
    /// <remarks>
    /// One entry per output rather than one document, because the reference takes a single key. A nested document
    /// could only be reached by a path that the reference grammar cannot express. Whether a value is sensitive travels
    /// with it, so the environment's outputs card knows what to mask without reading the build that produced it.
    /// </remarks>
    private static List<EnvironmentOutput> OutputsOf(string? json, IReadOnlyList<string> sensitive)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        using var document = JsonDocument.Parse(json);

        return document.RootElement.ValueKind == JsonValueKind.Object
            ?
            [
                .. document.RootElement.EnumerateObject().Select(property => new EnvironmentOutput(
                    property.Name,
                    property.Value.GetRawText(),
                    sensitive.Contains(property.Name, StringComparer.Ordinal)))
            ]
            : [];
    }
}
