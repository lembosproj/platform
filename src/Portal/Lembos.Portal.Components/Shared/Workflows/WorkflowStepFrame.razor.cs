using Lembos.Components.Icons;
using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// Something a notice names, linked where the notice names it. For example, the thing a release waits for to be built.
/// </summary>
public sealed record NoticeLink(string Text, string Href);

public partial class WorkflowStepFrame : ComponentBase, IAsyncDisposable
{
    [Inject] private PortalInterop Interop { get; set; } = null!;

    /// <summary>The step's name, for a screen reader. The steps beside it show the name on screen.</summary>
    [Parameter, EditorRequired] public string Label { get; set; } = null!;

    [Parameter] public StepStatus Status { get; set; }

    /// <summary>
    /// A word shown in place of the status's own word, where it says more: "Not reached", "Retrying".
    /// </summary>
    [Parameter] public string? StatusLabel { get; set; }

    /// <summary>What the step found, in a few words: "7 to add", "1 of 1", "3 of 6 done, 1 failed".</summary>
    [Parameter] public string? Found { get; set; }

    /// <summary>How long it took, or has been running or waiting.</summary>
    [Parameter] public string? Time { get; set; }

    /// <summary>The view switch and the actions, at the end of the head.</summary>
    [Parameter] public RenderFragment? Tools { get; set; }

    /// <summary>
    /// The one line a reader should know first. It says why the step failed, what it waits for, or why it did not run.
    /// </summary>
    [Parameter] public string? Notice { get; set; }

    /// <summary>How the notice is drawn: <c>error</c>, <c>wait</c> or <c>quiet</c>.</summary>
    [Parameter] public string NoticeTone { get; set; } = "quiet";

    /// <summary>
    /// What the notice names. It is linked at the first place the notice names it. Where the notice does not name it,
    /// the notice is drawn as plain text.
    /// </summary>
    [Parameter] public NoticeLink? NoticeLink { get; set; }

    /// <summary>A note that the caller draws under the notice. A log of one line is shown as a note.</summary>
    [Parameter] public RenderFragment? NoteContent { get; set; }

    /// <summary>What the step's type shows, or its log.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    private bool _noticeOpen;

    private string? _noticeFor;

    private ElementReference _text;

    /// <summary>
    /// The notice that the script last measured in the line it watches. Null while no notice is drawn.
    /// </summary>
    private string? _measured;

    private ElementReference? _watched;

    protected override void OnParametersSet()
    {
        // Another step's notice starts as one line again.
        if (_noticeFor != Notice)
            (_noticeFor, _noticeOpen) = (Notice, false);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Notice == _measured)
            return;

        _measured = Notice;

        try
        {
            if (_watched is { } gone && Notice is null)
            {
                _watched = null;
                await Interop.UnwatchClipAsync(gone);
            }
            else if (Notice is not null)
            {
                // Measured again for another step's notice: the line keeps its size while its text changes.
                await Interop.WatchClipAsync(_text);
                _watched = _text;
            }
        }
        catch (JSDisconnectedException)
        {
            // The reader left before the line was measured.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_watched is { } watched)
            await Interop.UnwatchClipAsync(watched);
    }

    private void ToggleNotice() => _noticeOpen = !_noticeOpen;

    /// <summary>
    /// The notice, split around the first place it names <see cref="NoticeLink"/>. The notice stays whole where it does
    /// not name it.
    /// </summary>
    private (string Before, NoticeLink? Link, string After) Parts(string notice) =>
        NoticeLink is { Text.Length: > 0 } link && notice.IndexOf(link.Text, StringComparison.Ordinal) is >= 0 and var at
            ? (notice[..at], link, notice[(at + link.Text.Length)..])
            : (notice, null, string.Empty);

    /// <summary>
    /// How many errors a tool's output holds. Terraform and Helm start each error's paragraph with <c>Error:</c>. The
    /// notice line shows only the first error, so it says when there are more.
    /// </summary>
    private static int ErrorCount(string notice) =>
        notice.Split('\n').Count(line => line.TrimStart().StartsWith("Error:", StringComparison.Ordinal));

    private string NoticeIcon => NoticeTone switch
    {
        "error" => LembosIcons.Ui.Failed,
        "wait" => LembosIcons.Progress.Waiting,
        _ => LembosIcons.Ui.Info
    };
}
