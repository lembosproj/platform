using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Catalog;

/// <summary>
/// The three lookups every catalog command repeats: load-or-404, reach, and name uniqueness.
/// </summary>
/// <remarks>
/// Constrained to <see cref="ICatalogEntity"/>, not to a base class. Api derives from <c>VersionedCatalogEntity</c>
/// and the other four from <c>CatalogEntity</c>, and that interface exists to provide exactly this shared shape.
/// <para>
/// The lookups are kept together so that their order is the same everywhere. Reach is always checked against the
/// loaded entity before anything else touches it. A handler that changed the entity first and checked authorization
/// after would raise domain events for a change the caller was never allowed to make.
/// </para>
/// </remarks>
internal static class CatalogHandlerSupport
{
    internal static async ValueTask<T> LoadReachableAsync<T>(
        Func<Guid, CancellationToken, Task<T?>> load,
        IOwnershipGuard ownership,
        Guid id,
        string entityType,
        CancellationToken ct) where T : class, ICatalogEntity
    {
        var entity = await load(id, ct) ?? throw new NotFoundException(entityType, id);
        await ownership.EnsureReachesAsync(entity.OwnerId, entity.Name.ToString(), ct);
        return entity;
    }

    internal static async ValueTask EnsureNameIsFreeAsync<T>(
        Func<QualifiedName, CancellationToken, Task<T?>> loadByName,
        QualifiedName name,
        Guid? exceptId,
        string entityType,
        CancellationToken ct) where T : class, ICatalogEntity
    {
        var existing = await loadByName(name, ct);
        if (existing is not null && existing.Id != exceptId)
            throw new OrchestratorDomainException($"{Article.CapitalBefore(entityType)} named '{name}' already exists.");
    }

    /// <summary>
    /// Resolves a blueprint and returns its type, so the aggregate can reject a mismatch. A Component
    /// cannot load the Blueprint aggregate itself, and without this a resource blueprint could be
    /// attached to a component and every deployment built from it would run the wrong blueprint.
    /// </summary>
    internal static async ValueTask<BlueprintType> ResolveBlueprintTypeAsync(
        IBlueprintReader blueprints,
        Guid blueprintId,
        CancellationToken ct)
    {
        var blueprint = await blueprints.GetAsync(blueprintId, ct)
            ?? throw new NotFoundException("Blueprint", blueprintId);
        return blueprint.Type;
    }

    /// <summary>Confirms a referenced software system exists before an aggregate is pointed at it.</summary>
    internal static async ValueTask EnsureSoftwareSystemExistsAsync(
        Domain.Aggregates.Catalog.SoftwareSystems.ISoftwareSystemReader systems,
        Guid softwareSystemId,
        CancellationToken ct)
    {
        if (await systems.GetAsync(softwareSystemId, ct) is null)
            throw new NotFoundException("SoftwareSystem", softwareSystemId);
    }
}
