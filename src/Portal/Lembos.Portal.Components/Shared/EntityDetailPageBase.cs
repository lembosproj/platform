using Lembos.Components.Icons;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using Common = Lembos.Portal.Components.Shared.Dialogs;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The detail half of a slice: one entity, fetched by the id in the route, with its tab in the URL.
/// </summary>
/// <remarks>
/// The third case is the one this class exists to get right. A list page has loading, failed and empty. A detail page
/// also has "the id in the URL names nothing", which is a request that <em>succeeded</em> and returned null. Shown as
/// a failure, it invites a retry that will never work. Shown as a spinner, it never ends. It is its own state, and it
/// says that the link is stale.
/// </remarks>
public abstract class EntityDetailPageBase<TEntity> : LembosPageBase where TEntity : class
{
    protected const string TabParam = "tab";

    /// <summary>The entity's id, from the route.</summary>
    [Parameter] public Guid Id { get; set; }

    protected abstract EntityType Type { get; }

    /// <summary>
    /// What the entity is called, once it is loaded. It fills the last segment of the breadcrumb trail and the
    /// document title.
    /// </summary>
    protected abstract string? EntityName { get; }

    /// <summary>
    /// The trail, read again on every publish. So a page that returns the loaded entity's name from
    /// <see cref="EntityName"/> needs nothing else to make the trail correct once its data arrives.
    /// </summary>
    protected override PageDescriptor? Descriptor => Type.Descriptor(EntityName);

    protected TEntity? Entity { get; private set; }

    /// <summary>What the open sheet edits, and the version its commands expect (ADR008).</summary>
    [Inject] protected EditedEntity Edited { get; set; } = null!;

    /// <summary>
    /// Re-reads the entity without the page showing that it is doing so.
    /// </summary>
    /// <remarks>
    /// <see cref="Load"/> sets <c>Busy</c> and re-renders the whole page. That is right when a reader asked for it,
    /// and wrong when something else did. A page that follows a running build re-reads itself every few seconds.
    /// Through <see cref="Load"/>, the page would reload under the reader: scroll position lost, open panes closed, a
    /// spinner over content that was already correct.
    /// <para>
    /// Errors are ignored. A background refresh that fails leaves what is on screen. That is a moment out of date,
    /// which is better than an error page for a request that nobody made.
    /// </para>
    /// </remarks>
    protected async Task RefreshQuietlyAsync()
    {
        try
        {
            var (error, entity) = await FetchAsync(ComponentCancellationToken);

            if (error is null && entity is not null)
            {
                Entity = entity;
                FollowShown(entity);
            }
        }
        catch (OperationCanceledException)
        {
            // The page went away.
        }
    }

    // ── Keeping up ──

    /// <summary>
    /// What makes this page re-read: its own entity, and everything the server announces on it (its runs, its
    /// instances, the releases that carry it). A page that shows more than its entity re-reads that too, after
    /// calling this.
    /// </summary>
    protected override Task OnActivitySettledAsync() => RefreshQuietlyAsync();

    /// <summary>
    /// The entities this page draws beside its own (a component's system, a system's domain), so that a rename of one
    /// shows here without a reload. None, unless a page overrides it.
    /// </summary>
    protected virtual IEnumerable<Guid> ParentsOf(TEntity entity) => [];

    /// <summary>Tells the watcher what is on screen now: the version shown, and the parents drawn beside it.</summary>
    private void FollowShown(TEntity entity)
    {
        Shows(Id, EntityShape.ConcurrencyTokenOf(entity));
        FollowParents(ParentsOf(entity));
    }

    protected bool Busy { get; private set; } = true;

    protected string? Error { get; private set; }

    /// <summary>True when the request succeeded and named nothing. Never true while busy or failed.</summary>
    protected bool NotFound => !Busy && Error is null && Entity is null;

    /// <summary>
    /// The page's tabs, by the key each has in the URL, in the order they render. See <see cref="TabKeys"/>.
    /// </summary>
    /// <remarks>
    /// Read on every render, not once, because some pages show a tab only for some entities. The list has to match
    /// the tabs on screen for a key to open the right one.
    /// </remarks>
    protected abstract IReadOnlyList<string> Tabs { get; }

    /// <summary>The tab the URL names, whether or not this page has it.</summary>
    protected string? RequestedTab { get; private set; }

    /// <summary>
    /// Which tab is open, from the URL.
    /// </summary>
    /// <remarks>
    /// So that "the spec tab of this API" is an address. A tab held only in a field is lost on refresh and cannot be
    /// sent to anyone. Sending it is exactly what someone wants to do with a page that shows them something
    /// surprising. A key that names no tab opens the first tab, as a stale link should.
    /// </remarks>
    protected int TabIndex => RequestedTab is { } key ? Math.Max(0, IndexOfTab(key)) : 0;

    /// <summary>One of this entity's tabs as an address, for a link that should open that tab.</summary>
    protected string TabHref(string tab) => $"{Type.HrefFor(Id)}?{TabParam}={Uri.EscapeDataString(tab)}";

    /// <summary>
    /// A dialog named in the URL waits for the entity that it takes its values from, and for what
    /// <see cref="OnEntityLoadedAsync"/> reads beside it.
    /// </summary>
    /// <remarks>
    /// A route may look for its row in that second read, as a component's spec versions are. Opened between the two,
    /// it found no row, counted the key as handled, and never opened.
    /// </remarks>
    protected override bool DialogsReady => Entity is not null && !_readingRelated;

    private bool _readingRelated;

    private async Task ReadRelatedAsync()
    {
        _readingRelated = true;
        try
        {
            await OnEntityLoadedAsync();
        }
        finally
        {
            _readingRelated = false;
        }
    }

    protected abstract Task<(string? Error, TEntity? Entity)> FetchAsync(CancellationToken cancellation);

    /// <summary>
    /// Runs once the entity is loaded, for whatever else the page shows about it, such as the systems under a domain
    /// or the components in a system.
    /// </summary>
    /// <remarks>
    /// A second request, not a deeper selection on the first. These are paged collections with their own totals.
    /// Putting them into the entity's own document would make one query that grows without limit as the collections
    /// grow.
    /// </remarks>
    protected virtual Task OnEntityLoadedAsync() => Task.CompletedTask;

    /// <remarks>
    /// The first tab is the bare address, so a link to the default view stays clean. A page belongs to the tab it was
    /// set on. List tabs share the same parameters, and without this the next tab would open on the last tab's page,
    /// or read its cursor.
    /// </remarks>
    protected void OnTabChanged(int index)
    {
        var parameters = PageInView.ParamsOf(null);
        parameters[TabParam] = index <= 0 || index >= Tabs.Count ? null : Tabs[index];
        SetQueryParams(parameters);
    }

    protected void OnTabChanged(string tab) => OnTabChanged(IndexOfTab(tab));

    private int IndexOfTab(string key)
    {
        for (var index = 0; index < Tabs.Count; index++)
        {
            if (string.Equals(Tabs[index], key, StringComparison.OrdinalIgnoreCase))
                return index;
        }

        return -1;
    }

    protected override void OnQueryParamsChanged(QueryParamState query) => RequestedTab = query.Get(TabParam);

    // ── Dialogs ──

    /// <summary>Runs <paramref name="open"/> against the loaded entity, if there is one this page acts on.</summary>
    /// <remarks>
    /// What a <see cref="DialogRoutes"/> entry calls. A dialog named in a stale or hand-edited URL then does nothing
    /// for an entity that it should not be offered on, instead of opening over it.
    /// </remarks>
    protected Task WithEntity(Func<TEntity, Task> open) =>
        Entity is { } entity && CanAct(entity) ? open(entity) : Task.CompletedTask;

    /// <summary>
    /// Whether this entity takes commands from this page at all. True unless a page says otherwise, for example for a
    /// built-in role, whose every command the server refuses.
    /// </summary>
    protected virtual bool CanAct(TEntity entity) => true;

    /// <summary>Opens a dialog and refetches the entity when it reports a change.</summary>
    /// <remarks>
    /// The whole entity, not a patch from what the command returned. A rename changes the breadcrumb and the title. A
    /// move changes the map and the parent link. A membership change changes a count on the overview. A command's own
    /// projection cannot show any of that.
    /// </remarks>
    protected async Task ShowDialogAsync<TDialog>(string title, DialogParameters parameters,
        MaxWidth maxWidth = MaxWidth.Small) where TDialog : IComponent
    {
        // Noted for the sheet, which follows the entity for as long as it is open and says when it moved.
        using var editing = Edited.Open(Id, EntityShape.ConcurrencyTokenOf(Entity));

        var dialog = await Dialogs.ShowAsync<TDialog>(title, parameters,
            new DialogOptions { MaxWidth = maxWidth, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await ReadAfterDialogAsync();
    }

    /// <summary>
    /// Reads the entity again after a sheet changed it. It reads quietly, as an announcement would, so the reader keeps
    /// their place. It goes through <see cref="Load"/> only where the entity is gone or cannot be read, which the
    /// page's own states show.
    /// </summary>
    /// <remarks>
    /// <see cref="Load"/> would put the page back into its loading state after every save, and that remounts
    /// everything under it. A long version's pane would go back to its top each time one of its rows was saved from a
    /// sheet.
    /// </remarks>
    private async Task ReadAfterDialogAsync()
    {
        string? error;
        TEntity? entity;

        try
        {
            (error, entity) = await FetchAsync(ComponentCancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (error is not null || entity is null)
        {
            await Load();
            return;
        }

        Entity = entity;
        FollowShown(entity);
        await ReadRelatedAsync();

        // A rename changes the breadcrumb, and a dialog that led to another names it in the URL, as after a load.
        RefreshBreadcrumbs();
        StateHasChanged();
        await OpenDialogFromUrlAsync();
    }

    /// <summary>A deliberate yes to a command with consequences, through <see cref="ConfirmDialog"/>.</summary>
    protected Task ConfirmAsync(
        string title, string message, string? consequence, string confirmLabel, string success,
        Func<Task<MutationOutcome>> command, Color confirmColor = Color.Warning) =>
        ShowDialogAsync<ConfirmDialog>(title, new DialogParameters<ConfirmDialog>
        {
            { dialog => dialog.Message, message },
            { dialog => dialog.Consequence, consequence },
            { dialog => dialog.ConfirmLabel, confirmLabel },
            { dialog => dialog.ConfirmColor, confirmColor },
            { dialog => dialog.SuccessMessage, success },
            { dialog => dialog.OnConfirm, command }
        });

    /// <summary>
    /// The same yes, for a command that records a reason, such as a suspension, a quarantine or a withdrawal.
    /// </summary>
    protected Task ReasonAsync(
        string title, string message, string? consequence, string confirmLabel, string success,
        Func<string, Task<MutationOutcome>> command, Color confirmColor = Color.Warning, RenderFragment? details = null) =>
        ShowDialogAsync<Common.ReasonDialog>(title, new DialogParameters<Common.ReasonDialog>
        {
            { dialog => dialog.Message, message },
            { dialog => dialog.Consequence, consequence },
            { dialog => dialog.Details, details },
            { dialog => dialog.ConfirmLabel, confirmLabel },
            { dialog => dialog.ConfirmColor, confirmColor },
            { dialog => dialog.SuccessMessage, success },
            { dialog => dialog.OnConfirm, command }
        });

    // ── The lifecycle every owned aggregate shares ──
    //
    // The act is the same on every kind, so the dialog and its wording are too; a page supplies only the command,
    // which keeps the dialogs from ever learning which aggregate they edit.

    protected Task RenameAsync(string currentName, Func<string, Task<MutationOutcome>> rename) =>
        ShowDialogAsync<Common.RenameDialog>($"Rename {currentName}", new DialogParameters<Common.RenameDialog>
        {
            { dialog => dialog.Type, Type },
            { dialog => dialog.CurrentName, currentName },
            { dialog => dialog.Rename, rename }
        });

    /// <param name="helper">
    /// What a description of this entity type is for. It is the one line that differs by type.
    /// </param>
    protected Task EditDescriptionAsync(
        string name, string? currentDescription, string helper, Func<string?, Task<MutationOutcome>> save) =>
        ShowDialogAsync<Common.EditDescriptionDialog>($"Describe {name}",
            new DialogParameters<Common.EditDescriptionDialog>
            {
                { dialog => dialog.CurrentDescription, currentDescription },
                { dialog => dialog.Helper, helper },
                { dialog => dialog.Save, save }
            });

    protected Task ChangeOwnerAsync(string name, GroupOption? currentOwner, Func<Guid, Task<MutationOutcome>> change) =>
        ShowDialogAsync<Common.ChangeOwnerDialog>($"Change owner of {name}",
            new DialogParameters<Common.ChangeOwnerDialog>
            {
                { dialog => dialog.Type, Type },
                { dialog => dialog.CurrentOwner, currentOwner },
                { dialog => dialog.ChangeOwner, change }
            });

    protected Task ArchiveAsync(
        string name, string message, string? consequence, string success, Func<Task<MutationOutcome>> archive) =>
        ConfirmAsync($"Archive {name}?", message, consequence, "Archive", success, archive);

    protected Task RestoreAsync(
        string name, string message, string success, Func<Task<MutationOutcome>> restore, string? consequence = null) =>
        ConfirmAsync($"Restore {name}?", message, consequence, "Restore", success, restore);

    /// <summary>
    /// The one of Archive and Restore that applies. They are offered as a pair because they are a pair: an archived
    /// entity is never also archivable, and a menu offering both would offer one that is refused.
    /// </summary>
    protected EntityAction ArchiveOrRestore(bool archived, string permission, string archiveKey = "archive",
        string restoreKey = "restore") =>
        archived
            ? new EntityAction("Restore", LembosIcons.Ui.Restore, permission, Opens(restoreKey), Destructive: true)
            : new EntityAction("Archive", LembosIcons.Ui.Archive, permission, Opens(archiveKey), Destructive: true);

    /// <summary>The id the page last loaded. Null until the first load.</summary>
    private Guid? _loadedId;

    [Inject] private PortalInterop Interop { get; set; } = null!;

    /// <summary>
    /// Set when the page arrives at an entity, so the load that follows moves focus to its title. A retry or a quiet
    /// refresh of the same entity leaves focus where the reader put it.
    /// </summary>
    private bool _focusTitle;

    /// <summary>
    /// Re-fetches whenever the route parameter changes, and only then.
    /// </summary>
    /// <remarks>
    /// Not <c>OnInitializedAsync</c>. Navigating from one entity of this type to another reuses the component, so a
    /// fetch made only on initialise leaves the first entity on screen under the second one's URL. That is a screen
    /// that names one thing and describes another.
    /// <para>
    /// Not on every call either. The router sets the route parameters again on every navigation, and a tab, a sheet
    /// or a filter is a navigation that changes only the query string. Loading again on each one put the whole page
    /// back in its loading state, so a click on a tab looked like a full page load. The query string has its own hooks.
    /// </para>
    /// </remarks>
    protected override async Task OnParametersSetAsync()
    {
        if (_loadedId == Id)
            return;

        _loadedId = Id;
        _focusTitle = RendererInfo.IsInteractive;
        await Load();
    }

    protected async Task Load()
    {
        Busy = true;
        Error = null;
        ReadingStarted();
        StateHasChanged();

        // Followed from the route, before the first read, so nothing committed during it is missed.
        Follow(Id);

        try
        {
            var (error, entity) = await FetchAsync(ComponentCancellationToken);

            Error = error;
            Entity = entity;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Busy = false;
        ReadingEnded();

        if (Entity is { } shown)
            FollowShown(shown);

        // Related data, after the entity and only if there is one — a page whose id names nothing must not
        // go on to fetch that entity's children.
        if (Entity is not null)
            await ReadRelatedAsync();

        // Published again now that the name is known. Set once on initialise so the header is never empty,
        // then corrected — rather than left blank until the fetch lands, which reads as a page with no title.
        RefreshBreadcrumbs();
        StateHasChanged();

        // The title exists only now, after the read; the router's focus ran before it (see focusTitle in portal.js).
        // Before a dialog the address names, which takes focus for itself.
        if (_focusTitle && Entity is not null)
        {
            _focusTitle = false;
            await Interop.FocusTitleAsync();
        }

        // A dialog named in the URL of the first request opens now, once its values exist to seed it. Load
        // runs again after every successful save, with the key still in the URL; the base knows that dialog
        // is already on screen and leaves it.
        await OpenDialogFromUrlAsync();
    }
}
