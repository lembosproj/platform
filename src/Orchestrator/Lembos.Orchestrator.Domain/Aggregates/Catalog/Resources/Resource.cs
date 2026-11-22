using Lembos.Core;
using Lembos.Core.Catalog;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;

/// <summary>
/// An external dependency (database, cache, queue) that is provisioned rather than deployed. Like
/// <see cref="Components.Component"/>, it declares what a system needs, never where or how the need is met. That state
/// differs per environment, so it lives on Delivery's WorkloadInstance.
/// </summary>
public class Resource : CatalogEntity, IArchivable
{
    public override string EntityType => CatalogEntityTypes.Resource;

    /// <summary>
    /// The logical blueprint that provisions this resource, never one of its versions. A placement is keyed on
    /// <c>(resource × environment × slot)</c>, so each environment realises the resource separately, and the version
    /// is on <c>WorkloadInstance.Desired</c>.
    /// </summary>
    public Guid BlueprintId { get; private set; }

    public ResourceStatus Status { get; private set; }


    /// <inheritdoc />

    public bool IsArchived => Status == ResourceStatus.Archived;
    public Guid SoftwareSystemId { get; private set; }
    public virtual SoftwareSystems.SoftwareSystem SoftwareSystem { get; private set; } = null!;

    private readonly List<CatalogDependency> _dependencies = [];
    public IReadOnlyCollection<CatalogDependency> Dependencies => _dependencies.AsReadOnly();

    // EF Core
    protected Resource() { }

    public Resource(
        QualifiedName name,
        Guid ownerId,
        Guid blueprintId,
        BlueprintType blueprintType,
        Guid softwareSystemId,
        IEnumerable<CatalogDependency>? dependencies,
        CatalogMetadata? metadata,
        Guid? createdById)
        : base(name, ownerId, metadata, createdById)
    {
        EnsureResourceBlueprint(blueprintId, blueprintType);
        if (softwareSystemId == Guid.Empty)
            throw new OrchestratorDomainException("System is required.");

        BlueprintId = blueprintId;
        SoftwareSystemId = softwareSystemId;
        Status = ResourceStatus.Active;

        ReplaceDependenciesInternal(dependencies);

        RaiseDomainEvent(new ResourceCreatedDomainEvent(Id, name.ToString(), softwareSystemId, blueprintId));
    }

    // ── Mutations ──

    /// <summary>
    /// <paramref name="newBlueprintType"/> comes from the caller, because a Resource cannot load the Blueprint
    /// aggregate. Without it, a component blueprint could be attached to a resource.
    /// </summary>
    public void ChangeBlueprint(Guid newBlueprintId, BlueprintType newBlueprintType, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        EnsureResourceBlueprint(newBlueprintId, newBlueprintType);
        if (BlueprintId == newBlueprintId)
            return;

        var oldBlueprintId = BlueprintId;
        BlueprintId = newBlueprintId;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ResourceBlueprintChangedDomainEvent(Id, oldBlueprintId, newBlueprintId));
    }

    private static void EnsureResourceBlueprint(Guid blueprintId, BlueprintType blueprintType)
    {
        if (blueprintId == Guid.Empty)
            throw new OrchestratorDomainException("A resource requires a blueprint.");
        if (blueprintType != BlueprintType.Resource)
            throw new OrchestratorDomainException(
                $"A resource's blueprint must be {Article.Before(BlueprintType.Resource)} blueprint, not {blueprintType}.");
    }

    public void ChangeSoftwareSystem(Guid newSoftwareSystemId, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (newSoftwareSystemId == Guid.Empty)
            throw new OrchestratorDomainException("System is required.");
        if (SoftwareSystemId == newSoftwareSystemId)
            return;

        var oldSoftwareSystemId = SoftwareSystemId;
        SoftwareSystemId = newSoftwareSystemId;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ResourceSoftwareSystemChangedDomainEvent(Id, oldSoftwareSystemId, newSoftwareSystemId));
    }

    public void ReplaceDependencies(IEnumerable<CatalogDependency>? dependencies, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        var previous = _dependencies.ToList();
        ReplaceDependenciesInternal(dependencies);

        if (previous.SequenceEqual(_dependencies))
            return;

        Touch(modifiedByUserId);

        RaiseDomainEvent(new ResourceDependenciesChangedDomainEvent(
            Id,
            [.. previous.Select(dependency => dependency.ToString())],
            [.. _dependencies.Select(dependency => dependency.ToString())]));
    }

    public void Archive(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status == ResourceStatus.Archived)
            throw new OrchestratorDomainException($"Resource '{Name}' is already archived.");

        Status = ResourceStatus.Archived;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityArchivedDomainEvent(Id, EntityType));
    }

    public void Restore(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status != ResourceStatus.Archived)
            throw new OrchestratorDomainException($"Resource '{Name}' is not archived.");

        Status = ResourceStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityRestoredDomainEvent(Id, EntityType));
    }

    private void ReplaceDependenciesInternal(IEnumerable<CatalogDependency>? dependencies)
    {
        _dependencies.Clear();

        if (dependencies is null)
            return;

        foreach (var dependency in dependencies.Distinct())
        {
            if (dependency.Type != CatalogDependencyType.DependsOn ||
                dependency.Target.Type != CatalogEntityTypes.Resource)
            {
                throw new OrchestratorDomainException(
                    $"A resource may only depend on other resources, not '{dependency}'.");
            }

            if (dependency.Target.Id == Id)
                throw new OrchestratorDomainException("A resource cannot depend on itself.");

            _dependencies.Add(dependency);
        }
    }
}
