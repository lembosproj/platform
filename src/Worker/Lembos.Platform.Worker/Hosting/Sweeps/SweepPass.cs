namespace Lembos.Platform.Worker.Hosting.Sweeps;

/// <summary>
/// One run of a sweep: ask what is due and act on it, until a page comes back short or acting on it changes nothing.
/// </summary>
/// <remarks>
/// Shared by every sweep. A run is bounded, so a first sweep over a year of history spreads over several runs instead
/// of growing one workflow's history without end, and for the audit log, instead of one long delete holding the table.
/// It is deterministic: workflow code calls it, and it calls only what it is handed.
/// </remarks>
internal static class SweepPass
{
    /// <param name="page">How many items one page asks for.</param>
    /// <param name="maxPages">How many pages one run goes through.</param>
    /// <param name="listDue">Asks the Orchestrator for up to a page of what is due.</param>
    /// <param name="act">Acts on a page, and says how many items it changed.</param>
    /// <returns>How many items changed in this run.</returns>
    public static async Task<int> RunAsync<T>(
        int page,
        int maxPages,
        Func<int, Task<IReadOnlyList<T>>> listDue,
        Func<IReadOnlyList<T>, Task<int>> act)
    {
        var changed = 0;

        for (var pass = 0; pass < maxPages; pass++)
        {
            var due = await listDue(page);

            if (due.Count == 0)
                break;

            var count = await act(due);
            changed += count;

            // A short page is the last one; a page where nothing changed would only be asked for again.
            if (due.Count < page || count == 0)
                break;
        }

        return changed;
    }
}
