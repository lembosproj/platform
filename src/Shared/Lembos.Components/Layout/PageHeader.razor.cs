using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Components.Layout;

public partial class PageHeader : ComponentBase
{
    /// <summary>
    /// A chip a page puts on the title's line from elsewhere in its markup, such as a detail page's band saying that
    /// something needs attention.
    /// </summary>
    public const string AttentionSection = "page-header-attention";

    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;

    /// <summary>What this aggregate is for, in a sentence. Taken from the Module doc under docs/domain.</summary>
    [Parameter] public string? Description { get; set; }

    /// <summary>
    /// The glyph of what the page is about (on a Portal page, its entity type), on a tile of its colour beside the
    /// title. The page shows what sort of thing it is about before the name is read.
    /// </summary>
    [Parameter] public string? Icon { get; set; }

    [Parameter] public Color IconColor { get; set; } = Color.Primary;

    /// <summary>
    /// A line under the description, for whatever a page needs to say about itself before its tabs.
    /// </summary>
    /// <remarks>
    /// A slot, not parameters, because Identity also renders this library and its pages have no audit trail.
    /// <para>
    /// <b>Not named <c>Meta</c>.</b> Razor matches element names against HTML's case-insensitively, so a child-content
    /// parameter called <c>Meta</c> is parsed as the void element <c>&lt;meta&gt;</c>. The error then blames the
    /// component around it for never being closed.
    /// </para>
    /// </remarks>
    [Parameter] public RenderFragment? Provenance { get; set; }

    /// <summary>
    /// What qualifies the name — its status, its lifecycle, its type — as chips on the title's line, where they are
    /// read with the name rather than at the far end of the row beside the actions.
    /// </summary>
    [Parameter] public RenderFragment? Chips { get; set; }

    /// <summary>The page's actions. Each one should be behind a <c>PermissionView</c> (ADR017).</summary>
    [Parameter] public RenderFragment? Actions { get; set; }
}
