using DispatchR.Abstractions.Send;
using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Versioning;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>
/// The full readiness of an environment draft. It is the aggregate's own reading, plus what only the other aggregates
/// can say: the blueprint version the draft is built from, its values against that version's inputs
/// (<see cref="EnvironmentVersionInputs"/>), and whether it would strand what is placed in its slots.
/// </summary>
/// <remarks>
/// The publish commands and the query share this one assembly, so what the version page shows and what publishing
/// refuses come from the same reading (ADR017).
/// <para>
/// <b>A blueprint version is required.</b> What an environment publishes to the workloads that run on it is a promise
/// that its environment blueprint makes. A component or resource is placed only where that promise covers what it reads
/// (ADR014). An environment that declares its outputs by hand makes no promise that anyone designed against. The check
/// runs at publish and not at draft, because a draft may name a blueprint version that is still being prepared
/// alongside it.
/// </para>
/// </remarks>
internal static class EnvironmentReadinessCheck
{
    /// <param name="resolution">
    /// The resolved values of each level. Their unresolved references are shown as cautions. Null when the caller only
    /// asks whether the version may publish, because a caution never decides that.
    /// </param>
    public static async ValueTask<DraftReadiness> AssessAsync(
        Environment environment,
        EnvironmentVersion version,
        IBlueprintReader blueprints,
        IExecutionTargetReader targets,
        IEnvironmentInstanceReader environmentInstances,
        IWorkloadInstanceReader workloadInstances,
        EnvironmentVersionResolutionDto? resolution,
        CancellationToken ct)
    {
        var (builtFrom, blueprintVersion) = await BuiltFromAsync(version, blueprints, ct);

        List<ReadinessItem> items =
        [
            builtFrom,
            new(EnvironmentSections.RunsOn, ReadinessStatus.Ready, EnvironmentTargetReadinessCheck.Summary(version))
        ];

        // Sections first, in the order the page reads them; what is wrong with each is added under it after.
        if (blueprintVersion is not null)
        {
            items.Add(Inputs(EnvironmentSections.Inputs, blueprintVersion.InputsAt(EnvironmentLevel.Foundation).Count(), "The blueprint takes nothing here."));
            items.Add(DeclaredOutputs(blueprintVersion));
        }

        items.Add(new ReadinessItem(EnvironmentSections.Slots, ReadinessStatus.Ready, version.Slots.Count == 1
            ? $"One slot, '{version.Slots[0].Name}'."
            : $"{version.Slots.Count} slots."));

        if (blueprintVersion is { HasSlotLevel: true })
            items.Add(Inputs(EnvironmentSections.SlotInputs, blueprintVersion.InputsAt(EnvironmentLevel.Slot).Count(), "The slot level takes nothing."));

        if (blueprintVersion is not null)
        {
            if (!blueprintVersion.HasSlotLevel && version.Slots.FirstOrDefault(slot => slot.InputValues.Count > 0) is { } valued)
            {
                items.Add(new ReadinessItem(EnvironmentSections.Slots, ReadinessStatus.Blocked,
                    $"'{valued.Name}' supplies values for a slot level, and the blueprint version has none — its slots "
                    + "are served by the foundation alone, so nothing would read them."));
            }

            items.AddRange(EnvironmentVersionInputs.Problems(version, blueprintVersion));

            if (resolution is not null)
                items.AddRange(Unresolved(resolution, blueprintVersion));
        }

        items.AddRange(await EnvironmentTargetReadinessCheck.ProblemsAsync(version, blueprintVersion, targets, ct));

        items.AddRange((await EnvironmentHandlers.StrandingProblemsAsync(environment, version, blueprints, workloadInstances, ct))
            .Select(problem => new ReadinessItem(EnvironmentSections.BuiltFrom, ReadinessStatus.Blocked,
                $"It would strand what is placed here: {problem} Keep publishing the name, or give the blueprint "
                + "version a fallback for it.")));

        // Against the version in force, which a draft is published over; one published at once checks this first.
        if (version.Status == VersionStatus.Draft)
        {
            items.AddRange((await EnvironmentHandlers.DroppedSlotProblemsAsync(
                    environment, [.. version.Slots.Select(slot => slot.Name)], environmentInstances, workloadInstances, ct))
                .Select(problem => new ReadinessItem(EnvironmentSections.Slots, ReadinessStatus.Blocked, problem)));
        }

        return environment.ReadinessOf(version).With(items);
    }

    /// <summary>
    /// What the version is built from, and that blueprint version when it belongs to an environment blueprint. The
    /// version's values are then checked against its inputs even before the blueprint version is published, so an
    /// author who prepares both sees both.
    /// </summary>
    private static async ValueTask<(ReadinessItem Item, EnvironmentBlueprintVersion? BlueprintVersion)> BuiltFromAsync(
        EnvironmentVersion version,
        IBlueprintReader blueprints,
        CancellationToken ct)
    {
        const string section = EnvironmentSections.BuiltFrom;

        var reference = version.BlueprintVersionRef;

        if (await blueprints.GetVersionByIdAsync(reference.Id, ct) is not { } blueprintVersion
            || await blueprints.GetAsync(blueprintVersion.BlueprintId, ct) is not { } blueprint)
        {
            return (new ReadinessItem(section, ReadinessStatus.Blocked, "The blueprint version it names no longer exists."), null);
        }

        if (blueprintVersion is not EnvironmentBlueprintVersion environmentBlueprintVersion)
        {
            return (new ReadinessItem(section, ReadinessStatus.Blocked,
                $"'{blueprint.Name}' is {Article.Before(blueprint.Type)} blueprint, and an environment is built from an environment "
                + "blueprint."), null);
        }

        var named = $"'{blueprint.Name}@{environmentBlueprintVersion.VersionTag}'";

        return (environmentBlueprintVersion.IsResolvable
            ? new ReadinessItem(section, ReadinessStatus.Ready, environmentBlueprintVersion.HasSlotLevel
                ? $"{named}. Each slot builds its slot level on top."
                : $"{named}. Slots are served by its foundation alone.")
            : new ReadinessItem(section, ReadinessStatus.Blocked,
                $"{named} is {environmentBlueprintVersion.Status}. An environment version may only be built from a published "
                + "blueprint version."), environmentBlueprintVersion);
    }

    private static ReadinessItem Inputs(string section, int count, string none) =>
        new(section, ReadinessStatus.Ready, count switch
        {
            0 => none,
            1 => "1 input, answered.",
            _ => $"{count} inputs, all answered."
        });

    private static ReadinessItem DeclaredOutputs(EnvironmentBlueprintVersion blueprintVersion)
    {
        var owed = blueprintVersion.EveryOutput.Count(at => at.Output.Source is DeclaredOutput);

        return new ReadinessItem(EnvironmentSections.DeclaredOutputs, ReadinessStatus.Ready, owed == 0
            ? "The blueprint publishes everything itself."
            : $"{owed} declared, as the blueprint asks.");
    }

    /// <summary>
    /// References in a level's answers to something that is not produced yet, most often by the foundation's provision.
    /// They are a caution, not a refusal, because a draft is read before anything has been built from it.
    /// </summary>
    /// <remarks>
    /// What the foundation publishes is produced before the slot level runs, in the same rollout. So a slot input that
    /// reads it is answered whenever the slot is built, and is no reason for caution.
    /// </remarks>
    private static IEnumerable<ReadinessItem> Unresolved(EnvironmentVersionResolutionDto resolution, EnvironmentBlueprintVersion blueprintVersion)
    {
        if (resolution.Foundation.Unresolved.Count > 0)
            yield return new ReadinessItem(EnvironmentSections.Inputs, ReadinessStatus.Caution, NotProducedYet(resolution.Foundation.Unresolved));

        if (!blueprintVersion.HasSlotLevel)
            yield break;

        var producedBefore = blueprintVersion.OutputsAt(EnvironmentLevel.Foundation)
            .Select(output => $"environment.outputs.{output.Name}")
            .ToHashSet(StringComparer.Ordinal);

        foreach (var slot in resolution.Slots)
        {
            if (slot.Unresolved.Where(reference => !producedBefore.Contains(reference)).ToList() is { Count: > 0 } unresolved)
                yield return new ReadinessItem(EnvironmentSections.SlotInputs, ReadinessStatus.Caution, $"'{slot.SlotName}': {NotProducedYet(unresolved)}");
        }
    }

    private static string NotProducedYet(IEnumerable<string> references)
    {
        var distinct = references.Distinct(StringComparer.Ordinal).ToList();

        return $"{string.Join(", ", distinct.Select(reference => $"'{reference}'"))} "
               + $"{(distinct.Count == 1 ? "reads" : "read")} what a provision has not produced yet.";
    }
}

/// <summary>
/// The status of each section of a draft environment version, and so whether the version can be published. Null for a
/// version that is not a draft, because it has nothing left to decide.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsRead)]
public sealed record GetEnvironmentVersionReadinessQuery(Guid Id, Guid VersionId)
    : IQuery<GetEnvironmentVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>;

internal sealed class GetEnvironmentVersionReadinessQueryHandler(
    IEnvironmentReader environments,
    IEnvironmentInstanceReader instances,
    IExecutionTargetReader targets,
    IBlueprintReader blueprints,
    IWorkloadInstanceReader workloadInstances)
    : IRequestHandler<GetEnvironmentVersionReadinessQuery, ValueTask<IReadOnlyList<ReadinessSectionDto>?>>
{
    public async ValueTask<IReadOnlyList<ReadinessSectionDto>?> Handle(
        GetEnvironmentVersionReadinessQuery request,
        CancellationToken cancellationToken)
    {
        var environment = await environments.GetAsync(request.Id, cancellationToken)
                          ?? throw new NotFoundException(EnvironmentHandlers.EntityType, request.Id);
        var version = environment.FindVersion(request.VersionId)
                      ?? throw new NotFoundException("Environment Version", request.VersionId);

        if (version.Status != VersionStatus.Draft)
            return null;

        var resolution = await EnvironmentVersionResolution.ResolveAsync(
            environment, version, instances, targets, blueprints, cancellationToken);

        return ReadinessSectionDto.From(await EnvironmentReadinessCheck.AssessAsync(
            environment, version, blueprints, targets, instances, workloadInstances, resolution, cancellationToken));
    }
}
