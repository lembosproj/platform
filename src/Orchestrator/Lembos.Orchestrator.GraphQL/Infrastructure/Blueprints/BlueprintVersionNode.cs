using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

// A version per blueprint type: an interface with what every version has, an interface between for a workload's, and a
// type each with only what its versions hold.
//
// A field worked out per request is declared on its interface, so a reader asks for it of any version, and resolved by
// every type with its own permission: a type inheriting an interface's resolver does not inherit its @authorize, and
// would serve the field to anyone. The interface's own resolver therefore refuses, and SchemaSurfaceTests holds that
// every type declares its own.

/// <summary>One version of a blueprint, read with a fragment per blueprint type.</summary>
[InterfaceType<BlueprintVersionDto>]
public static partial class BlueprintVersionNode
{
    /// <inheritdoc cref="BlueprintVersionFields.ReadinessAsync"/>
    public static Task<IReadOnlyList<ReadinessSectionDto>?> GetReadinessAsync([Parent] BlueprintVersionDto version) =>
        throw BlueprintVersionFields.Undeclared(version, "readiness");

    /// <inheritdoc cref="BlueprintVersionFields.UsedByAsync"/>
    public static Task<int> GetUsedByAsync([Parent] BlueprintVersionDto version) =>
        throw BlueprintVersionFields.Undeclared(version, "usedBy");
}

/// <summary>A component's or a resource's blueprint version: a workload's, naming what it runs on.</summary>
[InterfaceType<WorkloadBlueprintVersionDto>]
public static partial class WorkloadBlueprintVersionNode
{
    /// <inheritdoc cref="BlueprintVersionFields.RunsOnBlueprintsAsync"/>
    public static Task<IReadOnlyList<BlueprintModel>> GetRunsOnBlueprintsAsync([Parent] WorkloadBlueprintVersionDto version) =>
        throw BlueprintVersionFields.Undeclared(version, "runsOnBlueprints");
}

[ObjectType<EnvironmentBlueprintVersionDto>]
public static partial class EnvironmentBlueprintVersionNode
{
    /// <inheritdoc cref="BlueprintVersionFields.ReadinessAsync"/>
    [Operation<GetBlueprintVersionReadinessQuery>]
    public static Task<IReadOnlyList<ReadinessSectionDto>?> GetReadinessAsync(
        [Parent] EnvironmentBlueprintVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        BlueprintVersionFields.ReadinessAsync(version, mediator, cancellationToken);

    /// <inheritdoc cref="BlueprintVersionFields.UsedByAsync"/>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static Task<int> GetUsedByAsync(
        [Parent] EnvironmentBlueprintVersionDto version,
        ISubjectsUsingBlueprintVersionDataLoader subjectsUsing,
        CancellationToken cancellationToken) =>
        BlueprintVersionFields.UsedByAsync(version, subjectsUsing, cancellationToken);
}

[ObjectType<ComponentBlueprintVersionDto>]
public static partial class ComponentBlueprintVersionNode
{
    /// <inheritdoc cref="BlueprintVersionFields.ReadinessAsync"/>
    [Operation<GetBlueprintVersionReadinessQuery>]
    public static Task<IReadOnlyList<ReadinessSectionDto>?> GetReadinessAsync(
        [Parent] ComponentBlueprintVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        BlueprintVersionFields.ReadinessAsync(version, mediator, cancellationToken);

    /// <inheritdoc cref="BlueprintVersionFields.UsedByAsync"/>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static Task<int> GetUsedByAsync(
        [Parent] ComponentBlueprintVersionDto version,
        ISubjectsUsingBlueprintVersionDataLoader subjectsUsing,
        CancellationToken cancellationToken) =>
        BlueprintVersionFields.UsedByAsync(version, subjectsUsing, cancellationToken);

    /// <inheritdoc cref="BlueprintVersionFields.RunsOnBlueprintsAsync"/>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static Task<IReadOnlyList<BlueprintModel>> GetRunsOnBlueprintsAsync(
        [Parent] ComponentBlueprintVersionDto version,
        IBlueprintByIdDataLoader blueprintById,
        CancellationToken cancellationToken) =>
        BlueprintVersionFields.RunsOnBlueprintsAsync(version, blueprintById, cancellationToken);
}

[ObjectType<ResourceBlueprintVersionDto>]
public static partial class ResourceBlueprintVersionNode
{
    /// <inheritdoc cref="BlueprintVersionFields.ReadinessAsync"/>
    [Operation<GetBlueprintVersionReadinessQuery>]
    public static Task<IReadOnlyList<ReadinessSectionDto>?> GetReadinessAsync(
        [Parent] ResourceBlueprintVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        BlueprintVersionFields.ReadinessAsync(version, mediator, cancellationToken);

    /// <inheritdoc cref="BlueprintVersionFields.UsedByAsync"/>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static Task<int> GetUsedByAsync(
        [Parent] ResourceBlueprintVersionDto version,
        ISubjectsUsingBlueprintVersionDataLoader subjectsUsing,
        CancellationToken cancellationToken) =>
        BlueprintVersionFields.UsedByAsync(version, subjectsUsing, cancellationToken);

    /// <inheritdoc cref="BlueprintVersionFields.RunsOnBlueprintsAsync"/>
    [FieldPermission(PermissionNames.InfrastructureBlueprintsRead)]
    public static Task<IReadOnlyList<BlueprintModel>> GetRunsOnBlueprintsAsync(
        [Parent] ResourceBlueprintVersionDto version,
        IBlueprintByIdDataLoader blueprintById,
        CancellationToken cancellationToken) =>
        BlueprintVersionFields.RunsOnBlueprintsAsync(version, blueprintById, cancellationToken);
}

/// <summary>The fields a version has beyond its own row, written once for the types that declare them.</summary>
internal static class BlueprintVersionFields
{
    /// <summary>
    /// The error when an interface's resolver runs: a version type left the field to the interface, which has no
    /// permission.
    /// </summary>
    public static InvalidOperationException Undeclared(BlueprintVersionDto version, string field) =>
        new($"{version.GetType().Name} declares no '{field}' of its own; an inherited field carries no permission.");

    /// <summary>
    /// The status of each section of a draft, and so whether it can be published. Publishing refuses on the same
    /// reading (ADR017). Null for a version that is not a draft.
    /// </summary>
    /// <remarks>
    /// Per version rather than batched: a page reads it only for the draft it shows.
    /// </remarks>
    public static async Task<IReadOnlyList<ReadinessSectionDto>?> ReadinessAsync(
        BlueprintVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        version.Status != VersionStatus.Draft
            ? null
            : await mediator.SendAsync<GetBlueprintVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>(
                new GetBlueprintVersionReadinessQuery(version.Id), cancellationToken);

    /// <summary>
    /// How many components, resources or environments have a version in force made from this version. Check it before
    /// withdrawing a version.
    /// </summary>
    public static async Task<int> UsedByAsync(
        BlueprintVersionDto version,
        ISubjectsUsingBlueprintVersionDataLoader subjectsUsing,
        CancellationToken cancellationToken) =>
        await subjectsUsing.LoadAsync(version.Id, cancellationToken);

    /// <summary>
    /// The environment blueprints this version runs on. An editor shows them beside the contract they intersect to
    /// (ADR014).
    /// </summary>
    public static async Task<IReadOnlyList<BlueprintModel>> RunsOnBlueprintsAsync(
        WorkloadBlueprintVersionDto version,
        IBlueprintByIdDataLoader blueprintById,
        CancellationToken cancellationToken)
    {
        if (version.RunsOn is not { Count: > 0 } ids)
            return [];

        var found = await blueprintById.LoadAsync(ids, cancellationToken);
        return [.. found.OfType<BlueprintModel>().OrderBy(blueprint => blueprint.QualifiedName, StringComparer.Ordinal)];
    }
}
