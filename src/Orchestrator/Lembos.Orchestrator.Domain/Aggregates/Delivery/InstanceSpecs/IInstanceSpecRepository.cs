using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// Reading <see cref="InstanceSpec"/> without the means to change it.
/// </summary>
/// <remarks>
/// What a query takes when it has to ask the aggregate itself rather than read a projection — placement,
/// walks, impact and drain analysis (ADR008). Writes stay on <see cref="IInstanceSpecRepository"/>, which extends this.
/// </remarks>
public interface IInstanceSpecReader
{
    Task<InstanceSpec?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>The spec for a catalogue entry; there is one per entry.</summary>
    Task<InstanceSpec?> GetBySubjectIdAsync(Guid subjectId, CancellationToken ct = default);

    /// <summary>
    /// Every spec with at least one version that carries a release graph. A slot's drain plan reads them to find the
    /// promotions that would stop being reachable. The graph is a column rather than rows, so the caller filters by
    /// the environment a node names.
    /// </summary>
    Task<IReadOnlyList<InstanceSpec>> ListWithReleaseGraphsAsync(CancellationToken ct = default);

    /// <summary>
    /// Loads a spec version on its own, so an instance that pins a version id does not load the subject's whole
    /// history.
    /// </summary>
    Task<InstanceSpecVersion?> GetVersionByIdAsync(Guid versionId, CancellationToken ct = default);

    /// <summary>
    /// The spec versions still in service that read an output of <paramref name="target"/>: what blocks archiving it.
    /// </summary>
    /// <remarks>
    /// Published and deprecated versions count. A withdrawn one does not, because nothing may resolve through it. A
    /// projection rather than the aggregates, because the caller only needs to name what is in the way.
    /// </remarks>
    Task<IReadOnlyList<SpecVersionReference>> ListInServiceReferencesToAsync(
        EntityRef target,
        CancellationToken ct = default);

    /// <summary>
    /// The other direction: what the spec versions of each subject still in service read from other entries. A
    /// dependency they read cannot be removed (see <c>CatalogDependencyGuard</c>).
    /// </summary>
    /// <remarks>Counts the same versions as <see cref="ListInServiceReferencesToAsync"/>.</remarks>
    Task<IReadOnlyList<DependencyRead>> ListInServiceDependencyReadsAsync(
        IReadOnlyCollection<EntityRef> subjects,
        CancellationToken ct = default);
}

public interface IInstanceSpecRepository : IRepository<InstanceSpec>, IInstanceSpecReader
{
    InstanceSpec Add(InstanceSpec spec);
    void Update(InstanceSpec spec);
}

/// <summary>One spec version's reading of a catalogue entry, with just enough to name it to a person.</summary>
/// <param name="OutputKeys">Which of the entry's outputs it reads. Distinct, in name order.</param>
public sealed record SpecVersionReference(
    Guid VersionId,
    string VersionTag,
    string Status,
    Guid SubjectId,
    string SubjectQualifiedName,
    IReadOnlyList<string> OutputKeys);

/// <summary>One spec version still in service reading outputs of a catalogue entry its subject depends on.</summary>
/// <param name="OutputKeys">Which of the entry's outputs it reads. Distinct, in name order.</param>
public sealed record DependencyRead(
    EntityRef Subject,
    EntityRef Target,
    Guid VersionId,
    string VersionTag,
    IReadOnlyList<string> OutputKeys);
