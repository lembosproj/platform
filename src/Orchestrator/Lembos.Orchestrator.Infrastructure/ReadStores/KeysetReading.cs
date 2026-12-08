using GreenDonut.Data;
using Lembos.Orchestrator.Application.Common;

namespace Lembos.Orchestrator.Infrastructure.ReadStores;

/// <summary>Reads a keyset page of entities, for a read store to map to its models (ADR009).</summary>
internal static class KeysetReading
{
    /// <summary>
    /// One page of <paramref name="ordered"/>, after or before the caller's cursor, of at most
    /// <see cref="KeysetPages.MaxPageSize"/> rows.
    /// </summary>
    /// <remarks>
    /// The order must end on the id, or on something else unique. Two rows that tie have no order between them, so a
    /// cursor on one of them could skip the other or show it twice.
    /// </remarks>
    internal static async Task<Page<TEntity>> ReadPageAsync<TEntity>(
        this IQueryable<TEntity> ordered,
        PagingArguments paging,
        CancellationToken ct)
    {
        try
        {
            return await ordered.ToPageAsync(paging.Capped(), ct);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException
                                          && (paging.After is not null || paging.Before is not null))
        {
            // A cursor that does not parse is the caller's, not a fault here: one cut short in a link, or one from
            // another list, whose keys differ.
            throw KeysetPages.NotACursor(paging.After is not null ? nameof(paging.After) : nameof(paging.Before));
        }
    }
}
