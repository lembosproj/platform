namespace Lembos.Mcp.Tools;

/// <summary>
/// Every read tool: one per query of the published schema, generated and never written by hand (ADR009).
/// </summary>
/// <remarks>A mutation is no tool, because an agent reads and changes nothing (ADR006).</remarks>
public sealed class ReadToolCatalog
{
    private readonly Dictionary<string, ReadTool> _tools;

    private ReadToolCatalog(PublicSchema schema) =>
        _tools = schema.Queries.Select(query => new ReadTool(schema, query))
            .ToDictionary(tool => tool.Name, StringComparer.Ordinal);

    public static ReadToolCatalog FromPublishedSchema() => new(PublicSchema.Load());

    internal static ReadToolCatalog From(string schema) => new(PublicSchema.Parse(schema));

    /// <summary>Every tool, by name: a fixed order lets a client keep the list it was given.</summary>
    public IReadOnlyList<ReadTool> All =>
        [.. _tools.Values.OrderBy(tool => tool.Name, StringComparer.Ordinal)];

    public IReadOnlyList<ReadTool> OfferedTo(IReadOnlySet<string> permissions) =>
        [.. All.Where(tool => tool.IsOfferedTo(permissions))];

    /// <summary>The tool of this name, or null when there is none or this person is not offered it.</summary>
    public ReadTool? Find(string name, IReadOnlySet<string> permissions) =>
        _tools.GetValueOrDefault(name) is { } tool && tool.IsOfferedTo(permissions) ? tool : null;
}
