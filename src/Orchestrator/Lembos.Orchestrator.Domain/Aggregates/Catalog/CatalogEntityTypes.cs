namespace Lembos.Orchestrator.Domain.Aggregates.Catalog;

/// <summary>
/// The kebab-case type identifiers of the Catalog aggregates, as they appear in <see cref="SeedWork.EntityRef.Type"/>
/// and <see cref="SeedWork.IDomainEvent.EntityType"/>. Aggregates outside Catalog check refs against them too.
/// </summary>
public static class CatalogEntityTypes
{
    public const string BusinessDomain = "business-domain";

    public const string SoftwareSystem = "software-system";

    public const string Component = "component";

    public const string Api = "api";

    public const string Resource = "resource";
}
