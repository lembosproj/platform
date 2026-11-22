using DispatchR.Abstractions.Send;
using Lembos.Core;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>
/// The whole readiness of a spec draft: every problem that <see cref="IInstanceSpecInputValidator"/> finds, under
/// the section it is about, and a note for each section that has none.
/// </summary>
/// <remarks>
/// This lives here rather than on the aggregate because every check reads another aggregate: the blueprint version's
/// schema, the environments the version places in, and the specs that a dependency names. Publishing asks the
/// validator the same questions, so the readiness band and a refusal to publish come from one reading (ADR017).
/// </remarks>
internal static class SpecReadinessCheck
{
    /// <param name="departures">What the version leaves, as its release will act on it.</param>
    public static async ValueTask<DraftReadiness> AssessAsync(
        IInstanceSpecInputValidator validator,
        InstanceSpec spec,
        InstanceSpecVersion version,
        IReadOnlyList<ReleaseDeparture> departures,
        CancellationToken cancellationToken)
    {
        var problems = await validator.ProblemsAsync(
            spec, version.BlueprintVersionRef, version.InputValues, cancellationToken,
            version.Intent, version.ReleaseGraph, version.Retention);

        return new DraftReadiness([.. NotesOn(spec, version), .. Leaving(departures), .. problems]);
    }

    /// <summary>
    /// What the version leaves, shown in the section about where the version places. It is a caution, not a refusal.
    /// Leaving a place is the author's decision, and the author reads what the release does about each place before
    /// publishing (ADR005).
    /// </summary>
    private static IEnumerable<ReadinessItem> Leaving(IReadOnlyList<ReleaseDeparture> departures) =>
        departures.Select(departure => new ReadinessItem(
            InstanceSpecSections.DestinationsAndReleasePath,
            ReadinessState.Caution,
            $"Leaves {departure.EnvironmentName ?? "an environment"} · {departure.SlotName}: {departure.Detail}"));

    /// <summary>
    /// What each section says when nothing is wrong with it. These notes come first, so the sections appear in the
    /// page's order whatever section a problem names.
    /// </summary>
    private static IEnumerable<ReadinessItem> NotesOn(InstanceSpec spec, InstanceSpecVersion version)
    {
        yield return new ReadinessItem(InstanceSpecSections.BuiltAgainst, ReadinessState.Ready,
            "Its values are read and checked against this blueprint version.");

        // Where it runs and how a release walks there are one graph on the page, so one note: the environments, then
        // the path through them.
        yield return version.Intent is { Entries.Count: > 0 } intent
            ? new ReadinessItem(InstanceSpecSections.DestinationsAndReleasePath, ReadinessState.Ready,
                (intent.Entries.Count == 1 ? "Places in one environment" : $"Places in {intent.Entries.Count} environments")
                + (version.ReleaseGraph is { Nodes.Count: > 0 } graph
                    ? graph.Nodes.Count == 1 ? ", one stop." : $", {graph.Nodes.Count} stops."
                    : "; its releases walk them a stage at a time."))
            : new ReadinessItem(InstanceSpecSections.DestinationsAndReleasePath, ReadinessState.Caution,
                "Places nowhere: publishing it runs nothing until a version says where.");

        var overridden = version.Intent?.Entries.Count(entry => entry.InputOverrides.Count > 0 || entry.SlotOverrides.Count > 0) ?? 0;
        yield return new ReadinessItem(InstanceSpecSections.Inputs, ReadinessState.Ready,
            version.InputValues.Count switch { 0 => "No values of its own", 1 => "One value", var count => $"{count} values" }
            + (overridden == 0 ? "" : overridden == 1 ? ", one environment overriding" : $", {overridden} environments overriding")
            + "; every required input answered.");

        if (spec.Type == InstanceSpecType.Resource)
        {
            yield return new ReadinessItem(InstanceSpecSections.Retention, ReadinessState.Ready,
                (version.Retention ?? RetentionPolicy.Protected) switch
                {
                    { DeletionProtected: true } => "Protected from deletion.",
                    var retention => "May be torn down"
                                     + (retention.OrphanGrace is { } grace ? $" after {Article.Before(RetentionPolicy.GraceInWords(grace))} grace" : " at once")
                                     + (retention.SnapshotBeforeDecommission ? ", snapshot first." : ".")
                });
        }
    }
}

/// <summary>
/// The status of each section of a draft spec version, and so whether the draft can be published. Null for a version
/// that is not a draft, because it has nothing left to decide.
/// </summary>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetInstanceSpecVersionReadinessQuery(Guid Id, Guid VersionId)
    : IQuery<GetInstanceSpecVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>;

internal sealed class GetInstanceSpecVersionReadinessQueryHandler(
    IInstanceSpecReader specs,
    IInstanceSpecInputValidator validator,
    IWorkloadInstanceReader workloadInstances,
    IEnvironmentReader environments,
    IComponentReader components)
    : IRequestHandler<GetInstanceSpecVersionReadinessQuery, ValueTask<IReadOnlyList<ReadinessSectionDto>?>>
{
    public async ValueTask<IReadOnlyList<ReadinessSectionDto>?> Handle(
        GetInstanceSpecVersionReadinessQuery request,
        CancellationToken cancellationToken)
    {
        var spec = await specs.GetAsync(request.Id, cancellationToken)
                   ?? throw new NotFoundException(InstanceSpecHandlers.EntityType, request.Id);
        var version = spec.FindVersion(request.VersionId)
                      ?? throw new NotFoundException("Instance Spec Version", request.VersionId);

        if (version.Status != VersionStatus.Draft)
            return null;

        // On the path its release would walk, since whether a place is left as the release starts or once it has
        // reached the environment is what the author is told.
        var departures = await ReleaseDepartureResolver.OfVersionAsync(
            spec, version, await ReleasePathResolver.OfAsync(version, environments, cancellationToken),
            workloadInstances, specs, environments, components, cancellationToken);

        return ReadinessSectionDto.From(await SpecReadinessCheck.AssessAsync(validator, spec, version, departures, cancellationToken));
    }
}
