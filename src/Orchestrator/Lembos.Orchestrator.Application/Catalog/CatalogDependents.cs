namespace Lembos.Orchestrator.Application.Catalog;

/// <summary>
/// One entity that declares a dependency on another — the other end of <see cref="Common.CatalogDependencyDto"/>.
/// </summary>
/// <remarks>
/// A dependency is written on the dependent. A component says what it consumes and runs on. A resource says what it
/// needs provisioned first. Nothing is written on the target, so without this record a resource cannot say who uses
/// it, and a picture drawn from the target's side has only half its edges. This record reads that other half back.
/// </remarks>
/// <param name="SourceType">
/// The type of the dependent, in the words a reference uses: <c>component</c> or <c>resource</c>.
/// </param>
/// <param name="SourceStatus">
/// The dependent's own status, as a string because it is one of two closed sets: a component's or a resource's.
/// </param>
/// <param name="Type">
/// The relation, as the dependent declared it: <c>Provides</c>, <c>Consumes</c> or <c>DependsOn</c>.
/// </param>
public sealed record CatalogDependentDto(
    Guid SourceId,
    string SourceType,
    string SourceQualifiedName,
    string SourceStatus,
    string Type,
    Guid TargetId);

/// <summary>
/// Reads dependencies from the target's side.
/// </summary>
public interface ICatalogDependentReadStore
{
    /// <summary>
    /// Every dependent of each target, batched so a page of targets costs one read.
    /// </summary>
    /// <returns>Only the targets that have dependents. A target that has no key here has no dependents.</returns>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<CatalogDependentDto>>> GetDependentsAsync(
        IReadOnlyList<Guid> targetIds,
        CancellationToken ct = default);
}
