using Lembos.Core.Authorization;
using Lembos.Portal.Components.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What every Portal page, and every part of a page that opens dialogs, shares: its URL state and its
/// dialogs.
/// </summary>
/// <remarks>
/// <para>
/// <b>The URL carries dialog state.</b> A dialog opened only by a click cannot be linked to, does not survive a
/// refresh, and is lost when someone shares the address of what they are looking at. Reading it from the query string
/// makes "the teardown dialog for this placement" an address, and lets the back button close it. A tab of a page opens
/// its own dialogs, such as a row's Keep, Tear down and Cancel. So this is a component base and not a page base: the
/// tab reads the same address as the page.
/// </para>
/// <para>
/// <b>In-flight work is cancelled on navigation.</b> <see cref="ComponentCancellationToken"/> is cancelled on dispose.
/// A query that is still running when the reader moves on is then abandoned, and does not complete into a component
/// that nobody is looking at.
/// </para>
/// <para>
/// <b>Every component follows what it shows.</b> It names the entities and the type it draws through
/// <see cref="Follow"/>, <see cref="FollowParents"/>, <see cref="FollowRows"/> and <see cref="FollowTypeAsync"/>.
/// It reads again in <see cref="OnActivitySettledAsync"/> when any of them changes. This is ADR013, seen from the
/// page's side. The page bases do this for a detail page and a list page. A tab or a sheet that shows something of
/// its own does it for itself.
/// </para>
/// </remarks>
public abstract class LembosComponentBase : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    private IReadOnlyDictionary<string, string?> _previousParams =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private string _previousPath = string.Empty;

    [Inject] protected NavigationManager Navigation { get; set; } = null!;

    [Inject] protected IDialogService Dialogs { get; set; } = null!;

    [Inject] protected ISnackbar Snackbar { get; set; } = null!;

    [Inject] private AuthenticationStateProvider Authentication { get; set; } = null!;

    [Inject] private DialogKeyRegistry DeclaredDialogs { get; set; } = null!;

    [Inject] private IEntityActivityHub ActivityHub { get; set; } = null!;

    [Inject] private ILoggerFactory Loggers { get; set; } = null!;

    /// <summary>
    /// Cancelled when the component is disposed. Pass it to every call made from a lifecycle method.
    /// </summary>
    /// <remarks>
    /// Once the component is disposed, this returns a token that is already cancelled and does not read the disposed
    /// source. Work started by a dialog opened from the URL can ask for the token after the reader has navigated away.
    /// Reading a disposed source throws, and the exception would take the circuit down with it.
    /// </remarks>
    protected CancellationToken ComponentCancellationToken => _disposed ? new CancellationToken(canceled: true) : _cts.Token;

    protected override void OnInitialized()
    {
        DeclaredDialogs.Declare(this, DialogRoutes.Keys);
        Navigation.LocationChanged += OnLocationChanged;
        Authentication.AuthenticationStateChanged += OnAuthenticationStateChanged;
        _previousPath = new Uri(Navigation.Uri).AbsolutePath;

        // Synchronous hook first, during initialise, so a tab or filter read from the URL is already applied
        // for the first render rather than flipping into place after it.
        Apply(QueryParamState.Initial(Navigation.Uri));
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // After a render rather than when the key was read: the tab that may declare it mounts in that render.
        if (_undeclared is { } candidate)
        {
            _undeclared = null;

            if (OpenDialog == candidate && !DeclaredDialogs.IsDeclared(candidate))
                CloseDialog();
        }

        if (!firstRender)
            return;

        // The async hook runs here rather than in OnInitialized because its whole purpose is side effects —
        // opening a dialog, calling JS — and none of those are available while the component is still being
        // prerendered on the server.
        var state = QueryParamState.FromUri(Navigation.Uri, _previousParams);
        await OnQueryParamsChangedAsync(state);
        _previousParams = state.Snapshot();

        // A render of its own, as the navigation path has: what the hook resolved — the name of a filter's system
        // from the id in a pasted link — otherwise waits for the next unrelated render, and the filter shows as
        // unset above a list it is narrowing.
        StateHasChanged();

        await OpenDialogFromUrlAsync();
    }

    /// <summary>
    /// Called when query parameters change. Use it for assignments, such as a tab, a filter or a page number.
    /// </summary>
    protected virtual void OnQueryParamsChanged(QueryParamState query) { }

    /// <summary>
    /// Called when query parameters change. Use it for side effects, such as loading a tab's data or resolving a
    /// filter's name.
    /// </summary>
    protected virtual Task OnQueryParamsChangedAsync(QueryParamState query) => Task.CompletedTask;

    /// <summary>
    /// Runs both hooks again and treats every current parameter as new.
    /// </summary>
    /// <remarks>
    /// For a page whose route parameter changed. Its data loads again asynchronously, and a dialog keyed on the query
    /// string must not open until the entity it describes is loaded. Call this once the data is ready.
    /// </remarks>
    protected async Task ReprocessQueryParamsAsync()
    {
        var state = QueryParamState.Initial(Navigation.Uri);
        Apply(state);

        // Only once interactive. These hooks open dialogs and rewrite the query string, and doing either
        // during prerendering navigates on a request scope that is already being torn down.
        if (RendererInfo.IsInteractive)
            await OnQueryParamsChangedAsync(state);

        _previousParams = state.Snapshot();

        await OpenDialogFromUrlAsync();
    }

    /// <summary>Sets or removes query parameters and navigates, replacing the history entry.</summary>
    /// <remarks>
    /// Replace, not push. Otherwise a filter typed one character at a time would put a dozen entries in the history,
    /// and the back button would step back one keystroke at a time instead of leaving the page. A null value removes
    /// the parameter, so the URL carries only what is set.
    /// </remarks>
    protected void SetQueryParams(IReadOnlyDictionary<string, string?> parameters)
    {
        var uri = new Uri(Navigation.Uri);
        var merged = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var existing in QueryHelpers.ParseQuery(uri.Query))
            merged[existing.Key] = existing.Value.ToString();

        foreach (var (key, value) in parameters)
        {
            if (value is null)
                merged.Remove(key);
            else
                merged[key] = value;
        }

        // A navigation this component makes while one of its dialogs is open is that dialog's outcome — the range
        // a calendar applied — so it closes the dialog in the same step. Closing afterwards cannot: the address
        // this reads is the browser's, which has not yet caught up with the navigation just made, so the close
        // would write the old address back over the outcome.
        if (_shownDialog is not null)
        {
            merged.Remove(DialogParam);
            merged.Remove(DialogSubjectParam);
            _closedByOutcome = true;
        }

        var path = uri.GetLeftPart(UriPartial.Path);
        var target = merged.Count > 0 ? QueryHelpers.AddQueryString(path, merged) : path;

        // Nothing to do when the address already says this.
        //
        // A navigation that changes nothing is not free: it crosses the circuit to the browser, and on a
        // page that re-renders on a timer a component re-raising its unchanged selection turned into one
        // of those a second. What that produced, once the reader had closed the tab, was a JSDisconnected
        // exception per tick — a log full of failures for navigations nobody asked for.
        if (string.Equals(target, Navigation.Uri, StringComparison.Ordinal))
            return;

        Navigation.NavigateTo(target, replace: true);
    }

    protected void SetQueryParam(string key, string? value) =>
        SetQueryParams(new Dictionary<string, string?> { [key] = value });

    /// <summary>
    /// The address with one query parameter set, for a link and not a button. It is where
    /// <see cref="SetQueryParam"/> would go, so that a reader can follow it by keyboard or open it in another tab.
    /// </summary>
    protected string HrefWith(string key, string value) => HrefWith(new Dictionary<string, string?> { [key] = value });

    /// <summary>The address that opens one of this component's dialogs, for a link rather than a button.</summary>
    protected string DialogHref(string key, string? subject = null) =>
        HrefWith(new Dictionary<string, string?> { [DialogParam] = key, [DialogSubjectParam] = subject });

    /// <summary>The address with several query parameters set; a null value removes its parameter.</summary>
    protected string HrefWith(IReadOnlyDictionary<string, string?> parameters)
    {
        var uri = new Uri(Navigation.Uri);
        var merged = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (var existing in QueryHelpers.ParseQuery(uri.Query))
            merged[existing.Key] = existing.Value.ToString();

        foreach (var (key, value) in parameters)
        {
            if (value is null)
                merged.Remove(key);
            else
                merged[key] = value;
        }

        return QueryHelpers.AddQueryString(uri.GetLeftPart(UriPartial.Path), merged);
    }

    protected void RemoveQueryParam(string key) => SetQueryParam(key, null);

    // ── Dialogs ──

    /// <summary>The URL parameter that names the open dialog, as in <c>?dialog=rename</c>.</summary>
    protected const string DialogParam = "dialog";

    /// <summary>
    /// What the open dialog acts on, when it acts on one of several things that the page lists. For example
    /// <c>?dialog=withdraw-version&amp;for=1.2.0</c>.
    /// </summary>
    protected const string DialogSubjectParam = "for";

    /// <summary>The dialog key currently in the URL, or null.</summary>
    protected string? OpenDialog { get; private set; }

    /// <summary>What the dialog in the URL acts on, such as a version's tag or a row's id, or null.</summary>
    protected string? DialogSubject { get; private set; }

    /// <summary>
    /// The dialogs this component can open, keyed by the name that appears in the URL, each with the permission
    /// its action is offered under. A route reads <see cref="DialogSubject"/> for the row it acts on.
    /// </summary>
    /// <remarks>
    /// Named DialogRoutes and not Dialogs, because Dialogs is the dialog service. A property that hid it would take
    /// the name away, without a warning, from every component that calls Dialogs.ShowAsync.
    /// <para>
    /// Declared, not discovered. The keys are read once, on initialise, into the <see cref="DialogKeyRegistry"/>. The
    /// page drops from the URL a key that no component on screen declares. It leaves a key that a tab declares for that
    /// tab.
    /// </para>
    /// </remarks>
    protected virtual IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>();

    /// <summary>
    /// Whether this component drops a dialog key that no component on screen declares. A page does, once its own data
    /// has arrived, because the tabs that might declare the key have mounted by then. A component inside a page does
    /// not, because it cannot see its siblings.
    /// </summary>
    protected virtual bool ClearsUndeclaredDialogs => false;

    /// <summary>
    /// Whether what the dialogs act on has arrived. A dialog named in the URL waits for it, and the component
    /// calls <see cref="OpenDialogFromUrlAsync"/> once it has.
    /// </summary>
    /// <remarks>
    /// These dialogs start from the current values. For example, a rename box opens on the current name. A dialog
    /// opened before the fetch completes would be a form full of blanks, and saving it would save the blanks.
    /// </remarks>
    protected virtual bool DialogsReady => true;

    /// <summary>
    /// Goes to another page as a dialog's outcome, for example to open the thing that the dialog just created.
    /// </summary>
    /// <remarks>
    /// Marked as the dialog's outcome for the same reason that <see cref="SetQueryParams"/> marks one. Otherwise the
    /// close that follows reads the address that the browser has not left yet. It then writes the list's own URL back
    /// over the navigation, and the reader stays where they were.
    /// </remarks>
    protected void NavigateAway(string href)
    {
        if (_shownDialog is not null)
            _closedByOutcome = true;

        Navigation.NavigateTo(href);
    }

    /// <summary>
    /// Marks the dialog that is showing as ended by a navigation that another component makes, not by this component's
    /// own close. An example is the page that opens the release that a tab's drawer just created.
    /// </summary>
    /// <remarks>
    /// That navigation has to remove the key itself. Closing here afterwards cannot do it. The close would read an
    /// address that the browser has not caught up with yet, and write the key back over the outcome. The dialog would
    /// then open again over what it had just created.
    /// </remarks>
    protected void EndDialogByOutcome()
    {
        if (_shownDialog is not null)
            _closedByOutcome = true;
    }

    /// <summary>Puts a dialog's key in the URL. The navigation is what actually opens it.</summary>
    protected void OpenDialogByKey(string key, string? subject = null) =>
        SetQueryParams(new Dictionary<string, string?> { [DialogParam] = key, [DialogSubjectParam] = subject });

    /// <summary>An action that opens a dialog by putting its key in the URL.</summary>
    protected Func<Task> Opens(string key, string? subject = null) => () =>
    {
        OpenDialogByKey(key, subject);
        return Task.CompletedTask;
    };

    /// <summary>Takes the key out of the URL again once the dialog closes, however it closed.</summary>
    protected void CloseDialog() =>
        SetQueryParams(new Dictionary<string, string?> { [DialogParam] = null, [DialogSubjectParam] = null });

    /// <summary>
    /// Runs <paramref name="open"/> for the row that <see cref="DialogSubject"/> names, or does nothing when no row
    /// matches. A stale link, for example to a version that was withdrawn or a placement that was torn down, then
    /// opens nothing, not a dialog about something else.
    /// </summary>
    protected Task ForSubject<T>(IEnumerable<T> rows, Func<T, string> keyOf, Func<T, Task> open) where T : class =>
        DialogSubject is { Length: > 0 } subject
        && rows.FirstOrDefault(row => string.Equals(keyOf(row), subject, StringComparison.OrdinalIgnoreCase)) is { } row
            ? open(row)
            : Task.CompletedTask;

    private (string Key, string? Subject)? _shownDialog;

    private bool _closedByOutcome;

    /// <summary>A key that nothing had declared when it was read. It waits for the render that decides it.</summary>
    private string? _undeclared;

    /// <summary>
    /// Opens the dialog of this component that the URL names, once there is something for it to act on.
    /// </summary>
    protected async Task OpenDialogFromUrlAsync()
    {
        if (!RendererInfo.IsInteractive || !DialogsReady || OpenDialog is not { Length: > 0 } key)
            return;

        // Only that this dialog is already showing. Not "the parameter changed": the reload that follows a
        // successful save comes back through here with the key still in the URL, so a changed-check reopened
        // the dialog the moment it closed — the save succeeded, the snackbar appeared, and the form came
        // straight back as though nothing had happened.
        var shown = (key, DialogSubject);
        if (_shownDialog == shown)
            return;

        if (!DialogRoutes.TryGetValue(key, out var route))
        {
            // Stale, hand-edited, or a tab's that is not open: the address stops claiming a dialog nothing shows.
            // Checked once the next render has mounted whatever might declare it.
            if (ClearsUndeclaredDialogs && !DeclaredDialogs.IsDeclared(key))
            {
                _undeclared = key;
                StateHasChanged();
            }

            return;
        }

        _shownDialog = shown;
        _closedByOutcome = false;

        try
        {
            // The button's gate, applied to the address too. Refused, nothing opens and the key leaves the URL
            // like any other that leads nowhere.
            if (await HoldsAsync(route.Permission))
                await route.Open();
        }
        finally
        {
            // Cleared however the dialog ended — saved, cancelled, dismissed, or never opened because the row it
            // names is gone. Left behind, the key would reopen it on the next navigation that touched any other
            // parameter.
            _shownDialog = null;

            if (OpenDialog == key)
            {
                // Forgotten here, before the address catches up: the navigation re-renders the page first, and a
                // tab re-rendered with the key still remembered reopened the dialog it had just closed — a drawer
                // that took two clicks on its overlay to go. Forgotten when the dialog ended by its outcome too:
                // that navigation re-renders the page just the same, and a new release's drawer opened again over
                // the release it had created.
                OpenDialog = null;
                DialogSubject = null;

                if (!_closedByOutcome)
                    CloseDialog();
            }
        }
    }

    /// <summary>
    /// Whether the reader holds a permission. For an action built from data and not from markup, where a
    /// <c>PermissionView</c> cannot wrap it.
    /// </summary>
    protected async Task<bool> HoldsAsync(string permission) =>
        (await Authentication.GetAuthenticationStateAsync()).User.HasPermission(permission);

    // ── Keeping up ──

    private const string SubjectKeys = "subject";
    private const string ParentKeys = "parents";
    private const string RowKeys = "rows";
    private const string TypeKeys = "type";

    private ActivityWatcher? _watcher;

    /// <summary>Follows this component's keys and reads it again. Created on first use, and ended on dispose.</summary>
    protected ActivityWatcher Watcher =>
        _watcher ??= new ActivityWatcher(
            ActivityHub, Loggers.CreateLogger(GetType()), InvokeAsync, StateHasChanged,
            OnActivitySettledAsync, ComponentCancellationToken);

    /// <summary>
    /// Reads again what this component shows, once a burst of announcements about it has ended. It does this quietly,
    /// because the reader did not ask. A page that goes back to its loading state loses the reader's scroll position
    /// and open panels.
    /// </summary>
    protected virtual Task OnActivitySettledAsync() => Task.CompletedTask;

    /// <summary>
    /// Follows the one thing this component is about. Call it with the id from the route, before the first read.
    /// </summary>
    protected void Follow(Guid id) => Watcher.Follow(SubjectKeys, [ActivityKey.Entity(id)]);

    /// <summary>Follows the things this component draws beside its subject, replacing the last set.</summary>
    protected void FollowParents(IEnumerable<Guid> ids) =>
        Watcher.Follow(ParentKeys, ids.Distinct().Select(ActivityKey.Entity));

    /// <summary>Follows the rows a list shows, replacing the last page's.</summary>
    protected void FollowRows(IEnumerable<Guid> ids) =>
        Watcher.Follow(RowKeys, ids.Distinct().Select(ActivityKey.Entity));

    /// <summary>
    /// Follows the entities of a type as they are added and removed, if the reader may read that type.
    /// </summary>
    /// <remarks>
    /// Refused here, from the circuit's own permission claims, and not filtered on delivery. The pod's stream is opened
    /// as the Portal's watcher, which receives everything. So what a person's page may receive is decided at the only
    /// point that knows the person. A refusal only means a list that does not update on its own, and a reader without
    /// the permission has no such list anyway.
    /// </remarks>
    protected async Task FollowTypeAsync(string entityType)
    {
        if (EntityReadPermissions.For(entityType) is { } permission && await HoldsAsync(permission))
        {
            Watcher.Follow(TypeKeys, [ActivityKey.Type(entityType)]);
            return;
        }

        Watcher.Follow(TypeKeys, []);
    }

    /// <summary>
    /// Records which version of an entity is on screen, so that an announcement of that version does not cause another
    /// read.
    /// </summary>
    protected void Shows(Guid id, long? version) => Watcher.Shows(id, version);

    private void Apply(QueryParamState query)
    {
        OpenDialog = query.Get(DialogParam);
        DialogSubject = query.Get(DialogSubjectParam);
        OnQueryParamsChanged(query);
    }

    private async void OnLocationChanged(object? sender, LocationChangedEventArgs args)
    {
        var path = new Uri(args.Location).AbsolutePath;

        // The async hook and the dialog only when the query changed on the same page. A path change usually
        // means a different component is about to be rendered, and running them against the outgoing one opens
        // dialogs over data that is already being replaced.
        //
        // The new address is still read. The router keeps the component when only the route's id changes, such
        // as one component's page to another's, and without this the second showed the first one's tab, and a
        // dialog named in the link did not open. The detail page opens that dialog once its entity is loaded.
        if (!string.Equals(path, _previousPath, StringComparison.Ordinal))
        {
            _previousPath = path;

            var moved = QueryParamState.Initial(args.Location);
            Apply(moved);
            _previousParams = moved.Snapshot();
            return;
        }

        var state = QueryParamState.FromUri(args.Location, _previousParams);

        Apply(state);
        await OnQueryParamsChangedAsync(state);

        _previousParams = state.Snapshot();

        StateHasChanged();

        // Last, because it does not return until the dialog closes.
        await OpenDialogFromUrlAsync();
    }

    /// <summary>
    /// Reads again what the component shows once the person's permissions change (SessionAuthority). A field that a new
    /// read permission allows then appears, and a field whose permission was withdrawn is no longer shown.
    /// </summary>
    private void OnAuthenticationStateChanged(Task<AuthenticationState> _) => _watcher?.Resync();

    /// <summary>Runs first when the component is disposed, for what a derived class must let go of.</summary>
    protected virtual void OnDisposing() { }

    public void Dispose()
    {
        OnDisposing();
        DeclaredDialogs.Forget(this);
        Navigation.LocationChanged -= OnLocationChanged;
        Authentication.AuthenticationStateChanged -= OnAuthenticationStateChanged;

        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
        _watcher?.Dispose();

        GC.SuppressFinalize(this);
    }
}
