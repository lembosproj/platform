namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Whether a tab's sheet, such as a version or a workflow, slides in as it is drawn.
/// </summary>
/// <remarks>
/// It slides in when it opens while its tab is on screen. A sheet that is already open when the tab is shown simply
/// appears. MudTabs draws a tab again each time it is picked, so a sheet that slid in every time it was drawn would
/// slide in from the side again at every change of tab.
/// </remarks>
public sealed class SheetSlideIn
{
    private bool _seenClosed;

    /// <summary>True when the sheet is open and was opened after this tab was drawn with the sheet closed.</summary>
    public bool Slides { get; private set; }

    /// <summary>Records whether the sheet is open when the tab is drawn.</summary>
    public void Saw(bool open)
    {
        if (!open)
        {
            _seenClosed = true;
            Slides = false;
        }
        else if (_seenClosed)
        {
            Slides = true;
        }
    }
}
