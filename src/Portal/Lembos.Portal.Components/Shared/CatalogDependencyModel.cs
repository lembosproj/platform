using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The entity-type strings a dependency's target is named by.
/// </summary>
/// <remarks>
/// Kebab-case singular, which is what <c>CatalogEntityTypes</c> writes and what the command compares against. It is
/// not the plural route slug that an <see cref="EntityType"/> carries. The two look interchangeable but are not, which
/// is why they are named here and not spelled at each call site.
/// </remarks>
public static class CatalogTargetTypes
{
    public const string Component = "component";
    public const string Api = "api";
    public const string Resource = "resource";

    /// <summary>The entity type that a target type is browsed as.</summary>
    public static EntityType ToEntityType(string targetType) =>
        targetType switch
        {
            Api => EntityTypes.Apis,
            Component => EntityTypes.Components,
            _ => EntityTypes.Resources
        };

    /// <summary>The target type that names a browsable entity type.</summary>
    public static string FromEntityType(EntityType kind) =>
        kind.Slug switch
        {
            "components" => Component,
            "apis" => Api,
            _ => Resource
        };
}

/// <summary>
/// How one catalog entity relates to another.
/// </summary>
/// <remarks>
/// A closed set. The three are different questions, not degrees of one question: what this implements, what it calls,
/// and what has to exist before it can run.
/// </remarks>
public static class CatalogDependencyTypes
{
    public const string Provides = "Provides";
    public const string Consumes = "Consumes";
    public const string DependsOn = "DependsOn";

    public static IReadOnlyList<string> All { get; } = [Provides, Consumes, DependsOn];

    /// <summary>What each means, for a form where the names alone are not enough.</summary>
    public static string Describe(string type) =>
        type switch
        {
            Provides => "Implements this API",
            Consumes => "Calls this API",
            _ => "Needs this to run"
        };
}

/// <summary>A dependency's target, as a picker offers it.</summary>
public sealed record CatalogTargetOption(Guid Id, string QualifiedName, string TargetType);

/// <summary>
/// One row of the dependency editor.
/// </summary>
/// <remarks>
/// Mutable, unlike the other picker models, because the editor edits its rows in place. The alternative is to rebuild
/// the whole list on every keystroke in every row, which loses focus each time.
/// </remarks>
public sealed class CatalogDependencyDraft
{
    public string Type { get; set; } = CatalogDependencyTypes.DependsOn;

    /// <summary>
    /// What the target is: a component, an API, a resource. <see cref="Type"/>, beside it, is the relation.
    /// </summary>
    public EntityType TargetType { get; set; } = EntityTypes.Resources;

    public CatalogTargetOption? Target { get; set; }

    /// <summary>Complete enough to send. A row with no target is one somebody has started and not finished.</summary>
    public bool IsComplete => Target is not null;

    /// <summary>The row as the command takes it. Only a complete row can be sent.</summary>
    public CatalogDependencyInput ToInput() => new()
    {
        Type = Type,
        TargetType = Target!.TargetType,
        TargetId = Target.Id
    };
}
