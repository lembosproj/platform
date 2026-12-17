using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Shared.Search;

public partial class PortalSearchDialog : ComponentBase, IDisposable
{
    /// <summary>How many of each kind the search shows across all kinds; the list page or the kind's chip has more.</summary>
    private const int FewOfEach = 5;

    /// <summary>How many it shows of the one kind it is narrowed to. The server refuses more than 50.</summary>
    private const int ManyOfOne = 25;

    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;

    /// <summary>The entity whose documentation alone is searched, opened from its Docs tab; null for everything.</summary>
    [Parameter] public SearchScope? Scope { get; set; }

    /// <summary>Whether the search is narrowed to <see cref="Scope"/>: until the person widens it to everything.</summary>
    private bool Scoped => Scope is not null && _scoped;

    private bool _scoped = true;

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;
    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private PortalInterop Interop { get; set; } = null!;

    private IReadOnlyList<SearchKind> _kinds = [];
    private string? _text;
    private SearchKind? _only;
    private List<SearchGroup> _groups = [];
    private List<SearchHit> _hits = [];
    private int _selected = -1;
    private bool _busy;
    private string? _error;
    private CancellationTokenSource? _search;
    private MudTextField<string>? _field;

    private bool HasWords => _text is { Length: >= 2 };

    private string? SelectedId => _selected >= 0 && _selected < _hits.Count ? IdOf(_hits[_selected]) : null;

    protected override async Task OnInitializedAsync()
    {
        var user = (await Authentication.GetAuthenticationStateAsync()).User;
        _kinds = [.. SearchKinds.All.Where(kind => user.HasPermission(kind.Permission))];
    }

    /// <summary>The field has the focus as the dialog opens, so typing goes straight into it.</summary>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && _field is not null)
            await _field.FocusAsync();
    }

    private Task OnTextChanged(string? text)
    {
        _text = text?.Trim();
        return SearchAsync();
    }

    private Task NarrowAsync(SearchKind? kind)
    {
        _only = kind;
        return SearchAsync();
    }

    private Task ScopeAsync(bool scoped)
    {
        _scoped = scoped;
        _only = null;
        return SearchAsync();
    }

    private async Task SearchAsync()
    {
        _search?.Cancel();
        _search?.Dispose();
        _search = null;
        _error = null;
        _selected = -1;

        if (!HasWords)
        {
            _groups = [];
            _hits = [];
            _busy = false;
            return;
        }

        var search = _search = new CancellationTokenSource();
        var text = _text!;
        bool Asks(string key) =>
            _kinds.Any(kind => kind.Key == key)
            && (Scoped ? key == "documentation" : _only is null || _only.Key == key);

        _busy = true;
        StateHasChanged();

        IOperationResult<ISearchPortalResult> result;

        try
        {
            result = await Orchestrator.SearchPortal.ExecuteAsync(
                text, Scoped ? Scope!.SubjectId : null, _only is null && !Scoped ? FewOfEach : ManyOfOne,
                Asks("documentation"), Asks("businessDomains"), Asks("softwareSystems"), Asks("components"),
                Asks("apis"), Asks("resources"), Asks("blueprints"), Asks("environments"), Asks("executionTargets"),
                Asks("policies"), Asks("groups"), Asks("users"),
                search.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // A search typed on since this one started has replaced it.
        if (search.IsCancellationRequested)
            return;

        _busy = false;

        if (result.IsErrorResult() || result.Data is not { } data)
        {
            _error = result.Errors.FirstOrDefault()?.Message ?? "The search could not be made.";
            _groups = [];
            _hits = [];
            return;
        }

        _groups =
        [
            .. _kinds
                .Select(kind => kind.Read(data, text, Scoped ? Scope!.SubjectId : null) is { Total: > 0 } found ? new SearchGroup(kind, found.Total, found.Hits) : null)
                .OfType<SearchGroup>()
        ];
        _hits = [.. _groups.SelectMany(group => group.Hits)];
        _selected = _hits.Count > 0 ? 0 : -1;
    }

    private int IndexOf(SearchHit hit) => _hits.IndexOf(hit);

    private static string IdOf(SearchHit hit) => $"portal-search-{hit.Key.Replace(':', '-')}";

    /// <summary>Up and down move through what was found, and Enter opens the one chosen.</summary>
    private async Task OnKeyDownAsync(KeyboardEventArgs key)
    {
        if (_hits.Count == 0)
            return;

        switch (key.Key)
        {
            case "ArrowDown":
                _selected = Math.Min(_selected + 1, _hits.Count - 1);
                break;
            case "ArrowUp":
                _selected = Math.Max(_selected - 1, 0);
                break;
            case "Enter" when _selected >= 0 && _hits[_selected].Href is { } href:
                Close();
                Navigation.NavigateTo(href);
                return;
            default:
                return;
        }

        // The dialog's content is drawn by its own container, which a key press in it does not redraw.
        Dialog.StateHasChanged();

        if (SelectedId is { } id)
            await Interop.KeepInViewAsync($"#{id}");
    }

    private void Close() => Dialog.Close();

    public void Dispose()
    {
        _search?.Cancel();
        _search?.Dispose();
    }
}
