using Lembos.Core;
using Lembos.Core.Catalog;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;

/// <summary>
/// A deployable unit of software. It declares what exists and what it needs, never where it runs or at what version.
/// Those answers differ per environment and slot, so they live on Delivery's WorkloadInstance.
/// </summary>
public class Component : CatalogEntity, IArchivable
{
    public override string EntityType => CatalogEntityTypes.Component;

    /// <summary>
    /// The logical blueprint that defines what this component is, never one of its versions. The version that runs is
    /// on Delivery's <c>WorkloadInstance.Desired</c>, per environment.
    /// </summary>
    public Guid BlueprintId { get; private set; }

    public LifecycleStage Lifecycle { get; private set; } = null!;
    public ComponentStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == ComponentStatus.Archived;
    public Guid? ParentComponentId { get; private set; }
    public virtual Component? ParentComponent { get; private set; }
    public Guid SoftwareSystemId { get; private set; }
    public virtual SoftwareSystems.SoftwareSystem SoftwareSystem { get; private set; } = null!;

    // Dependency edges held as references, not as the other aggregate roots.
    private readonly List<CatalogDependency> _dependencies = [];
    public IReadOnlyCollection<CatalogDependency> Dependencies => _dependencies.AsReadOnly();

    public IEnumerable<CatalogDependency> ProvidedApis =>
        _dependencies.Where(dependency => dependency.Type == CatalogDependencyType.Provides);

    public IEnumerable<CatalogDependency> ConsumedApis =>
        _dependencies.Where(dependency => dependency.Type == CatalogDependencyType.Consumes);

    public IEnumerable<CatalogDependency> DependsOn =>
        _dependencies.Where(dependency => dependency.Type == CatalogDependencyType.DependsOn);

    // EF Core
    protected Component() { }

    public Component(
        QualifiedName name,
        Guid ownerId,
        Guid blueprintId,
        BlueprintType blueprintType,
        LifecycleStage lifecycle,
        Guid? parentComponentId,
        Guid softwareSystemId,
        IEnumerable<CatalogDependency>? dependencies,
        CatalogMetadata? metadata,
        Guid? createdById)
        : base(name, ownerId, metadata, createdById)
    {
        EnsureComponentBlueprint(blueprintId, blueprintType);
        if (softwareSystemId == Guid.Empty)
            throw new OrchestratorDomainException("System is required.");
        if (parentComponentId == Id)
            throw new OrchestratorDomainException("A component cannot be its own parent.");

        BlueprintId = blueprintId;
        Lifecycle = lifecycle ?? throw new OrchestratorDomainException("Component lifecycle is required.");
        ParentComponentId = parentComponentId;
        SoftwareSystemId = softwareSystemId;
        Status = ComponentStatus.Active;

        ReplaceDependenciesInternal(dependencies);

        RaiseDomainEvent(new ComponentCreatedDomainEvent(
            Id, name.ToString(), softwareSystemId, blueprintId, lifecycle.Value));
    }

    // ── Mutations ──

    /// <summary>
    /// <paramref name="newBlueprintType"/> comes from the caller, because a Component cannot load the Blueprint
    /// aggregate. Without it, a resource blueprint could be attached to a component.
    /// </summary>
    public void ChangeBlueprint(Guid newBlueprintId, BlueprintType newBlueprintType, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        EnsureComponentBlueprint(newBlueprintId, newBlueprintType);
        if (BlueprintId == newBlueprintId)
            return;

        var oldBlueprintId = BlueprintId;
        BlueprintId = newBlueprintId;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ComponentBlueprintChangedDomainEvent(Id, oldBlueprintId, newBlueprintId));
    }

    private static void EnsureComponentBlueprint(Guid blueprintId, BlueprintType blueprintType)
    {
        if (blueprintId == Guid.Empty)
            throw new OrchestratorDomainException("A component requires a blueprint.");
        if (blueprintType != BlueprintType.Component)
            throw new OrchestratorDomainException(
                $"A component's blueprint must be {Article.Before(BlueprintType.Component)} blueprint, not {blueprintType}.");
    }

    public void ChangeLifecycle(LifecycleStage newLifecycle, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (newLifecycle is null)
            throw new OrchestratorDomainException("Lifecycle cannot be empty.");
        if (Lifecycle == newLifecycle)
            return;

        var oldLifecycle = Lifecycle;
        Lifecycle = newLifecycle;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ComponentLifecycleChangedDomainEvent(Id, oldLifecycle.Value, newLifecycle.Value));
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

        RaiseDomainEvent(new ComponentSoftwareSystemChangedDomainEvent(Id, oldSoftwareSystemId, newSoftwareSystemId));
    }

    /// <summary>
    /// <paramref name="newParentAncestorIds"/> is the full ancestor chain of <paramref name="newParentComponentId"/>,
    /// including itself. The caller reads it, because one instance cannot see the rest of the hierarchy.
    /// </summary>
    public void ChangeParent(
        Guid? newParentComponentId,
        IReadOnlyCollection<Guid> newParentAncestorIds,
        Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (newParentComponentId is not null && newParentAncestorIds.Contains(Id))
            throw new OrchestratorDomainException(
                $"Cannot set parent component '{newParentComponentId}': would create a cyclic component hierarchy.");
        if (ParentComponentId == newParentComponentId)
            return;

        var oldParentComponentId = ParentComponentId;
        ParentComponentId = newParentComponentId;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ComponentParentChangedDomainEvent(Id, oldParentComponentId, newParentComponentId));
    }

    public void ReplaceDependencies(IEnumerable<CatalogDependency>? dependencies, Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        var previous = _dependencies.ToList();
        ReplaceDependenciesInternal(dependencies);

        if (previous.SequenceEqual(_dependencies))
            return;

        Touch(modifiedByUserId);

        RaiseDomainEvent(new ComponentDependenciesChangedDomainEvent(
            Id,
            [.. previous.Select(dependency => dependency.ToString())],
            [.. _dependencies.Select(dependency => dependency.ToString())]));
    }

    public void Archive(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status == ComponentStatus.Archived)
            throw new OrchestratorDomainException($"Component '{Name}' is already archived.");

        Status = ComponentStatus.Archived;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new CatalogEntityArchivedDomainEvent(Id, EntityType));
    }

    public void Restore(Guid modifiedByUserId)
    {
        RequireActor(modifiedByUserId);

        if (Status != ComponentStatus.Archived)
            throw new OrchestratorDomainException($"Component '{Name}' is not archived.");

        Status = ComponentStatus.Active;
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
            if (dependency.Target.Type == CatalogEntityTypes.Component && dependency.Target.Id == Id)
                throw new OrchestratorDomainException("A component cannot depend on itself.");

            _dependencies.Add(dependency);
        }
    }
}
