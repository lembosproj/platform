using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// A detail page about something that has versions, with the one in view carried in the URL.
/// </summary>
/// <remarks>
/// What is in view lives in the URL (ADR017). A question such as "What did this declare when that instance was
/// deployed" is answered by sending a link, and a page that can only show what is current cannot link to the answer.
/// Without this base class, five pages would each write out the same parameter, the same fallback and the same link
/// builder by hand.
/// <para>
/// <b>A stale link falls back</b> to the version in force, then to the newest, instead of rendering an empty tab. A
/// withdrawn version should take the reader to what is current, not to something that looks broken.
/// </para>
/// <para>
/// The versions do not have to come from the entity's own document. A component's versions are its spec's versions,
/// read by a second query. All this class needs is the list, newest first, and which version is in force.
/// </para>
/// </remarks>
public abstract class VersionedEntityDetailPageBase<TEntity, TVersion> : EntityDetailPageBase<TEntity>
    where TEntity : class
    where TVersion : class
{
    protected const string VersionParam = "version";

    /// <summary>Every version, newest first: the one somebody wants is almost always the latest.</summary>
    protected abstract IReadOnlyList<TVersion> Versions { get; }

    protected abstract string TagOf(TVersion version);

    /// <summary>The version in force, or whatever this kind calls the one it resolves to. Null when none is.</summary>
    protected abstract TVersion? Current { get; }

    /// <summary>What the switcher calls <see cref="Current"/> beside its tag.</summary>
    protected virtual string CurrentLabel => "in force";

    /// <summary>The status the switcher shows for a version, coloured the way every status chip is.</summary>
    protected virtual object? StatusOf(TVersion version) => null;

    /// <summary>A version's notes, under its tag in the table of versions.</summary>
    protected virtual string? NotesOf(TVersion version) => null;

    /// <summary>
    /// What the table's details column says of a version in a line: when and by whom it was published and where it is
    /// in use (<see cref="Versions.VersionLine"/>). Null leaves it empty.
    /// </summary>
    protected virtual string? SummaryOf(TVersion version) => null;

    /// <summary>Joins a summary's parts, skipping the ones that say nothing.</summary>
    protected static string? Summarise(params string?[] parts) =>
        parts.Where(part => part is { Length: > 0 }).ToList() is { Count: > 0 } said ? string.Join(" · ", said) : null;

    /// <summary>The tag the URL names, whether or not it still names anything.</summary>
    protected string? RequestedVersion { get; private set; }

    /// <summary>The version in view: the one the URL names, else the one in force, else the newest.</summary>
    protected TVersion? Selected =>
        Versions.FirstOrDefault(version => TagOf(version) == RequestedVersion)
        ?? Current
        ?? Versions.FirstOrDefault();

    /// <summary>
    /// Whether a version is open beside the list, which is when the address names a version that exists. Otherwise the
    /// tab shows the table of every version, which is how the Activity tab opens too.
    /// </summary>
    protected bool VersionOpen =>
        RequestedVersion is { } requested && Versions.Any(version => TagOf(version) == requested);

    /// <summary>Back to the table of versions.</summary>
    protected void CloseVersion() => OnVersionChanged(null);

    /// <summary>The versions as the switcher lists them.</summary>
    protected IReadOnlyList<SwitchOption<string>> VersionOptions =>
    [
        .. Versions.Select(version => new SwitchOption<string>(
            TagOf(version),
            TagOf(version),
            StatusOf(version),
            ReferenceEquals(version, Current) ? CurrentLabel : null,
            Notes: NotesOf(version),
            Summary: SummaryOf(version)))
    ];

    /// <summary>
    /// The versions tab, showing one version.
    /// </summary>
    /// <remarks>
    /// A URL, not a click handler, so that a version row can be middle-clicked and copied. That is the reason the
    /// version is in the query string.
    /// </remarks>
    protected string VersionHref(string tag) =>
        $"{TabHref(TabKeys.Versions)}&{VersionParam}={Uri.EscapeDataString(tag)}";

    protected virtual void OnVersionChanged(string? tag) => SetQueryParam(VersionParam, tag);

    protected override void OnQueryParamsChanged(QueryParamState query)
    {
        base.OnQueryParamsChanged(query);
        RequestedVersion = query.Get(VersionParam);
    }

    /// <summary>Opens a dialog about one version, named in the URL by its tag.</summary>
    protected void OpenVersionDialog(string key, TVersion version) => OpenDialogByKey(key, TagOf(version));

    /// <summary>What a <see cref="LembosComponentBase.DialogRoutes"/> entry about one version calls.</summary>
    protected Task ForVersion(Func<TVersion, Task> open) => ForSubject(Versions, TagOf, open);

    /// <summary>
    /// What a route about a draft's section calls. It does nothing for a version that is no longer a draft, so a stale
    /// link opens no sheet for content that is frozen.
    /// </summary>
    protected Task ForDraft(Func<TVersion, Task> open) =>
        ForVersion(version => StatusOf(version) is VersionStatus.Draft ? open(version) : Task.CompletedTask);

    /// <summary>
    /// Opens a dialog about one row of a version, such as an input or a slot, named in the URL as "<c>tag|row</c>".
    /// </summary>
    protected void OpenRowDialog(string key, TVersion version, string row) => OpenDialogByKey(key, $"{TagOf(version)}|{row}");

    /// <summary>
    /// What a route about one row of a draft calls, with the version and the row that the URL names. It does nothing
    /// for a version that is no longer a draft, or for an address that names no row.
    /// </summary>
    protected Task ForDraftRow(Func<TVersion, string, Task> open)
    {
        var subject = DialogSubject ?? string.Empty;
        var bar = subject.LastIndexOf('|');

        if (bar < 1 || bar == subject.Length - 1)
            return Task.CompletedTask;

        var (tag, row) = (subject[..bar], subject[(bar + 1)..]);

        return Versions.FirstOrDefault(ver => TagOf(ver) == tag) is { } version && StatusOf(version) is VersionStatus.Draft
            ? open(version, row)
            : Task.CompletedTask;
    }

    // ── A version's lifecycle ──
    //
    // The acts that retire a version, worded the same way on every versioned kind; a page supplies what each one means
    // for its kind and the command that does it. Publishing a draft is the shared PublishDraftSheet (ADR017).

    /// <remarks>
    /// A deprecated version still resolves. That is what makes deprecating the reversible step next to withdrawing.
    /// </remarks>
    protected Task DeprecateVersionAsync(
        TVersion version, string message, Func<string, Task<MutationOutcome>> deprecate) =>
        ReasonAsync($"Deprecate '{TagOf(version)}'?", message, null, "Deprecate",
            $"Version '{TagOf(version)}' deprecated.", deprecate);

    protected Task WithdrawVersionAsync(
        TVersion version, string message, string? consequence, Func<string, Task<MutationOutcome>> withdraw) =>
        ReasonAsync($"Withdraw '{TagOf(version)}'?", message, consequence, "Withdraw",
            $"Version '{TagOf(version)}' withdrawn.", withdraw);
}
