using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class StatusBand : ComponentBase
{
    /// <summary>The outlet at the top of a detail page's Overview tab, where the band is drawn.</summary>
    public const string OverviewSection = "status-band-overview";

    /// <summary>
    /// The figures. Three to five.
    /// </summary>
    /// <remarks>
    /// The limit is not enforced, but it is real. At six figures the row wraps on a laptop into something that looks
    /// like two bands, and a reader stops treating it as one answer.
    /// </remarks>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>
    /// What happened that changes how every figure above reads, such as the environment being torn down, and the act
    /// that answers it. Drawn above the figures, in the same card, so it is read first. Null for none.
    /// </summary>
    [Parameter] public RenderFragment? Alert { get; set; }
}
