namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One thing inside a software system, whatever its type.
/// </summary>
/// <remarks>
/// A system holds three types of thing, read by three queries that return three generated types. The reader does not
/// think of them as three lists. They think "what is in this system". Mapping them onto one row type lets a single
/// table answer that question, with the type as a column. With a tab per type, somebody would have to visit three tabs
/// to find one name.
/// <para>
/// <see cref="Detail"/> is the one fact for each type that is worth a column: a component's lifecycle, an API's
/// published version, and nothing for a resource. Showing the columns of every type together would leave the table
/// three quarters empty. Dropping them all would lose the one thing that tells a production API from a draft one.
/// </para>
/// </remarks>
public sealed record CatalogEntry(
    Guid Id,
    EntityType Type,
    string QualifiedName,
    string? Description,
    string? Lifecycle,
    object Status,
    string? Detail = null)
{
    public string Href => Type.HrefFor(Id);
}
