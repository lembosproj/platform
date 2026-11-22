using Microsoft.AspNetCore.Components;

namespace Lembos.Components.Layout;

public partial class AfterAMoment : ComponentBase, IDisposable
{
    /// <summary>How long a wait runs before it is drawn.</summary>
    public static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(250);

    private readonly CancellationTokenSource _gone = new();

    private bool _shown;

    /// <summary>An outer wait that this one is drawn inside. It is already shown, so this one shows at once.</summary>
    [CascadingParameter] private AfterAMoment? Outer { get; set; }

    [Parameter] public RenderFragment? ChildContent { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (Outer is not null)
        {
            _shown = true;
            return;
        }

        try
        {
            await Task.Delay(Moment, _gone.Token);
            _shown = true;
        }
        catch (OperationCanceledException)
        {
            // The read came back first and took the wait away.
        }
    }

    public void Dispose()
    {
        _gone.Cancel();
        _gone.Dispose();
    }
}
