namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How to count a tab whose content is read only when it is opened, set as its <c>MudTabPanel</c>'s <c>Tag</c>.
/// <see cref="DetailTabs"/> reads it when the page is drawn, so the tab's chip is on the bar before the tab is opened,
/// as the counts the page already holds are.
/// </summary>
/// <param name="Read">The count, or null where it could not be read. A chip left off says less than a wrong one.</param>
/// <param name="Revision">
/// The page's revision of what the tab shows. The count is read again when it moves: the tab's own content reports a
/// new count only while it is open, so work started from another tab left the chip at the old count.
/// </param>
public sealed record TabCounter(Func<CancellationToken, Task<int?>> Read, int Revision = 0);
