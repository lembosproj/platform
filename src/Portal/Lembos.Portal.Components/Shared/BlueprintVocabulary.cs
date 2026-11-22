namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What a blueprint provisions, spelled the way the domain serialises it.
/// </summary>
/// <remarks>
/// The type is fixed for a blueprint's life, and pins match on it: a resource's spec must never be offered a blueprint
/// that builds an environment. The strings are named once here, not at each dropdown and each filter, because they are
/// compared, not parsed. A lower-cased spelling would match no rows, and the page would look like an empty catalogue,
/// not like a wrong filter.
/// </remarks>
public static class BlueprintTypes
{
    public const string Component = "Component";
    public const string Resource = "Resource";
    public const string Environment = "Environment";

    /// <summary>
    /// The two types a catalogue entry points at come first, then the type that builds the place things run in. That
    /// is the order in which a reader meets them.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [Component, Resource, Environment];

    /// <summary>What choosing each one means, for the form where the choice cannot be taken back.</summary>
    public static string Explain(string? type) => type switch
    {
        Component => "Deploys a component — a chart, a manifest set, a serverless package.",
        Resource => "Provisions a resource — a database, a cache, a queue, a bucket.",
        Environment => "Provisions the substrate an environment needs before anything deploys into it.",
        _ => string.Empty
    };
}

/// <summary>
/// The tools a blueprint version can be applied with.
/// </summary>
/// <remarks>
/// A closed set in the domain, unlike the list page's free-text tool filter. That filter is open on purpose, because it
/// matches whatever the read model already holds. This is the set a form may choose from. Offering anything else here
/// produces a refusal that the reader cannot act on.
/// </remarks>
public static class Tools
{
    public const string Terraform = "Terraform";
    public const string OpenTofu = "OpenTofu";
    public const string Helm = "Helm";

    public static IReadOnlyList<string> All { get; } = [Terraform, OpenTofu, Helm];

    /// <summary>Whether the tool applies a module, which keeps state and needs providers, and not a chart.</summary>
    public static bool IsModule(string? tool) =>
        string.Equals(tool, Terraform, StringComparison.OrdinalIgnoreCase)
        || string.Equals(tool, OpenTofu, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The two levels at which an environment blueprint's version is built, as the API names them. A workload's version has
/// no level, and nothing it holds names a level.
/// </summary>
public static class EnvironmentLevels
{
    public const string Foundation = "Foundation";
    public const string Slot = "Slot";
}
