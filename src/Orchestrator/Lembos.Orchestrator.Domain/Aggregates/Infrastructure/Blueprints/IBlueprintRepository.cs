using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Reads <see cref="Blueprint"/> without the means to change it, for a query that must ask the aggregate itself rather
/// than read a projection (ADR008).
/// </summary>
public interface IBlueprintReader
{
    Task<Blueprint?> GetAsync(Guid id, CancellationToken ct = default);
    Task<Blueprint?> GetByQualifiedNameAsync(QualifiedName name, CancellationToken ct = default);

    /// <summary>
    /// Loads a version without its blueprint. An instance pins a version id, and working out what that pin means does
    /// not need the blueprint's whole history.
    /// </summary>
    Task<BlueprintVersion?> GetVersionByIdAsync(Guid versionId, CancellationToken ct = default);

    /// <summary>
    /// Blueprints of one type, for whoever chooses among them. A resource need must never be offered a blueprint that
    /// provisions an environment.
    /// </summary>
    Task<IReadOnlyList<Blueprint>> GetActiveByTypeAsync(
        BlueprintType type,
        CancellationToken ct = default);

    /// <summary>
    /// Versions whose own artifact is of <paramref name="sourceType"/> and is fetched from a location that names
    /// <paramref name="host"/>, newest first. These are the candidates a credential is checked against.
    /// </summary>
    /// <remarks>
    /// Narrowed by host only. <c>Credential.MatchLength</c> decides whether a source falls under a credential's prefix,
    /// and a prefix comparison here would be a second definition of that rule.
    /// </remarks>
    Task<IReadOnlyList<BlueprintVersion>> GetVersionsFetchedFromHostAsync(
        BlueprintArtifactSourceType sourceType,
        string host,
        int take,
        CancellationToken ct = default);

    /// <summary>
    /// Published versions whose availability has not been checked since <paramref name="staleBefore"/>: the work list
    /// for the availability prober. A draft has nothing pinned to it, so a broken artifact behind one harms nobody yet.
    /// </summary>
    Task<IReadOnlyList<BlueprintVersion>> GetPublishedVersionsNeedingAvailabilityCheckAsync(
        DateTimeOffset staleBefore,
        CancellationToken ct = default);
}

public static class BlueprintReaderExtensions
{
    /// <summary>
    /// Loads a version as <typeparamref name="TVersion"/>, such as the version an environment is built from or a spec's
    /// workload. Null where there is no such version, or where it is of another type.
    /// </summary>
    public static async Task<TVersion?> GetVersionByIdAsync<TVersion>(
        this IBlueprintReader reader,
        Guid versionId,
        CancellationToken ct = default)
        where TVersion : BlueprintVersion =>
        await reader.GetVersionByIdAsync(versionId, ct) as TVersion;
}

public interface IBlueprintRepository : IRepository<Blueprint>, IBlueprintReader
{
    Blueprint Add(Blueprint blueprint);
    void Update(Blueprint blueprint);
}
