using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// A connection's <c>pageInfo { ...PageLinks }</c>, as the server answers it, for a test about paging.
/// </summary>
/// <remarks>
/// A cursor is named for its page and its direction, <c>after-3</c> or <c>before-3</c>, so a test can say which cursor
/// a link carries without inventing one.
/// </remarks>
internal static class PageInfos
{
    /// <param name="backward">The pages before the one read, nearest last, as the server lists them.</param>
    /// <param name="forward">The pages after the one read, nearest first.</param>
    public static IPageLinks Around(
        IReadOnlyList<int> backward,
        IReadOnlyList<int> forward,
        bool? hasPreviousPage = null,
        bool? hasNextPage = null) =>
        Stub.Of<IPageLinks>(new
        {
            HasPreviousPage = hasPreviousPage ?? backward.Count > 0,
            HasNextPage = hasNextPage ?? forward.Count > 0,
            BackwardCursors = Stub.ListFor<IPageLinks>(
                nameof(IPageLinks.BackwardCursors),
                [.. backward.Select(page => (object)new { Page = page, Cursor = Before(page) })]),
            ForwardCursors = Stub.ListFor<IPageLinks>(
                nameof(IPageLinks.ForwardCursors),
                [.. forward.Select(page => (object)new { Page = page, Cursor = After(page) })])
        });

    public static string After(int page) => $"after-{page}";

    public static string Before(int page) => $"before-{page}";
}
