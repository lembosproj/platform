using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

/// <summary>What every Catalog type has, whichever base it derives from.</summary>
public interface ICatalogEntity : IHasQualifiedName
{
    Guid Id { get; }

    /// <summary>Kebab-case type identifier, matching <see cref="IDomainEvent.EntityType"/>.</summary>
    string EntityType { get; }

    CatalogMetadata Metadata { get; }

    Guid OwnerId { get; }

    /// <summary>This entity as a reference other Modules can hold.</summary>
    EntityRef ToRef();
}
