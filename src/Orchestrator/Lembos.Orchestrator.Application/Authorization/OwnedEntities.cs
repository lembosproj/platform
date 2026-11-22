using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Authorization;

/// <summary>
/// Loads an owned aggregate and refuses it unless the caller's reach covers its owner. In every module, a command
/// handler that changes an owned aggregate calls this first.
/// </summary>
internal static class OwnedEntities
{
    internal static async ValueTask<T> LoadReachableAsync<T>(
        Func<Guid, CancellationToken, Task<T?>> load,
        IOwnershipGuard ownership,
        Guid id,
        string entityType,
        Func<T, string> describe,
        CancellationToken ct) where T : IOwnedEntity<Group>
    {
        var entity = await load(id, ct) ?? throw new NotFoundException(entityType, id);
        await ownership.EnsureReachesAsync(entity.OwnerId, describe(entity), ct);
        return entity;
    }

    /// <summary>
    /// For an aggregate that is named by what it refers to (a spec by its subject), not by a name of its own.
    /// </summary>
    internal static async ValueTask<T> LoadReachableAsync<T>(
        Func<Guid, CancellationToken, Task<T?>> load,
        IOwnershipGuard ownership,
        Guid id,
        string entityType,
        Func<T, EntityRef> reference,
        Func<T, Func<string, string>?> describe,
        CancellationToken ct) where T : IOwnedEntity<Group>
    {
        var entity = await load(id, ct) ?? throw new NotFoundException(entityType, id);
        await ownership.EnsureReachesAsync(entity.OwnerId, reference(entity), describe(entity), ct);
        return entity;
    }
}
