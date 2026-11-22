using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories;

/// <summary>Walks a self-referencing hierarchy upward, nearest first, including the starting node.</summary>
/// <remarks>
/// Iterative in C# rather than a recursive CTE, so the same code runs on Postgres and on the SQLite the repository
/// tests use. The hierarchies here are a few levels deep, so the extra round trips cost little. The caller supplies
/// the query, because EF cannot translate a delegate invoked inside a <c>Where</c>. The aggregate prevents cycles, but
/// a visited set still guards the walk, so a cycle in the database cannot make it loop.
/// </remarks>
internal static class AncestorWalk
{
    internal readonly record struct Node(Guid Id, Guid? ParentId);

    internal static async Task<IReadOnlyList<Guid>> ClimbAsync(
        Func<Guid, IQueryable<Node>> nodeAt,
        Guid startId,
        CancellationToken ct)
    {
        var chain = new List<Guid>();
        var visited = new HashSet<Guid>();
        Guid? currentId = startId;

        while (currentId is { } id && visited.Add(id))
        {
            var node = await nodeAt(id).FirstOrDefaultAsync(ct);
            if (node == default)
                break;

            chain.Add(node.Id);
            currentId = node.ParentId;
        }

        return chain;
    }
}
