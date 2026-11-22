using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

public enum CatalogDependencyType
{
    /// <summary>This entity implements an Api.</summary>
    Provides = 1,

    /// <summary>This entity calls an Api implemented elsewhere.</summary>
    Consumes = 2,

    /// <summary>This entity needs another Component or Resource to function.</summary>
    DependsOn = 3
}

/// <summary>
/// One edge in the catalog graph: what this entity provides, consumes or depends on. It holds an
/// <see cref="EntityRef"/> rather than a navigation, so loading one aggregate never loads another.
/// </summary>
public sealed class CatalogDependency : ValueObject
{
    public CatalogDependencyType Type { get; private set; }
    public EntityRef Target { get; private set; } = null!;

    // EF Core
    private CatalogDependency() { }

    public CatalogDependency(CatalogDependencyType type, EntityRef target)
    {
        if (!Enum.IsDefined(type))
            throw new OrchestratorDomainException($"Invalid dependency type '{type}'.");
        if (target is null)
            throw new OrchestratorDomainException("Dependency target is required.");

        ValidateTargetType(type, target);

        Type = type;
        Target = target;
    }

    public static CatalogDependency Provides(Guid apiId) =>
        new(CatalogDependencyType.Provides, EntityRef.To(CatalogEntityTypes.Api, apiId));

    public static CatalogDependency Consumes(Guid apiId) =>
        new(CatalogDependencyType.Consumes, EntityRef.To(CatalogEntityTypes.Api, apiId));

    public static CatalogDependency OnComponent(Guid componentId) =>
        new(CatalogDependencyType.DependsOn, EntityRef.To(CatalogEntityTypes.Component, componentId));

    public static CatalogDependency OnResource(Guid resourceId) =>
        new(CatalogDependencyType.DependsOn, EntityRef.To(CatalogEntityTypes.Resource, resourceId));

    public override string ToString() => $"{Type} {Target}";

    private static void ValidateTargetType(CatalogDependencyType type, EntityRef target)
    {
        switch (type)
        {
            case CatalogDependencyType.Provides:
            case CatalogDependencyType.Consumes:
                if (target.Type != CatalogEntityTypes.Api)
                    throw new OrchestratorDomainException(
                        $"A '{type}' dependency must target an api, not '{target.Type}'.");
                break;

            case CatalogDependencyType.DependsOn:
                if (target.Type is not (CatalogEntityTypes.Component or CatalogEntityTypes.Resource))
                    throw new OrchestratorDomainException(
                        $"A '{type}' dependency must target a component or a resource, not '{target.Type}'.");
                break;
        }
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Type;
        yield return Target;
    }
}
