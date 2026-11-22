using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;


namespace Lembos.Orchestrator.GraphQL.Common;

/// <summary>Adapts the read stores' page to the schema's offset paging (ADR009).</summary>
/// <remarks>
/// <c>PagedResult</c>'s <c>Page</c> and <c>PageSize</c> never reach the schema. Callers see <c>skip</c> and
/// <c>take</c>.
/// </remarks>
internal static class OffsetPaging
{
    /// <summary>Turns a caller's <c>skip</c>/<c>take</c> into the page the read stores expect.</summary>
    internal static (int Page, int PageSize) ToPage(int? skip, int? take)
    {
        var pageSize = Math.Clamp(take ?? Paging.DefaultPageSize, 1, Paging.MaxPageSize);
        var offset = Math.Max(skip ?? 0, 0);

        // Offsets that do not land on a page boundary are rounded down to the page containing them, because
        // the store pages rather than offsets. The segment reports the real total either way.
        return (offset / pageSize + 1, pageSize);
    }

    internal static CollectionSegment<T> ToSegment<T>(this PagedResult<T> page) where T : class =>
        new(
            [.. page.Items],
            new CollectionSegmentInfo(
                hasNextPage: page.HasNextPage,
                hasPreviousPage: page.Page > Paging.DefaultPage),
            page.TotalCount);
}
