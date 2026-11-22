namespace Lembos.Portal.Components.Shared;

/// <remarks>
/// In code-behind, not in the component's <c>@code</c>, because plain C# reads these members (the pages that fetch a
/// page of contents), and the formatter compiles without the Razor generator.
/// </remarks>
public partial class CatalogEntryTable
{
    /// <summary>The chip value for no type filter. It is not a type slug, so it cannot collide with one.</summary>
    public const string AllTypes = "*";

    public const int PerPage = 15;
}
