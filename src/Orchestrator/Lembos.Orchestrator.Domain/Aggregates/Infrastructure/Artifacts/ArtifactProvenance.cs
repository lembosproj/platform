using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;

/// <summary>Where an artifact came from and what has been attested about it.</summary>
/// <remarks>Policies read these facts through <c>PolicyFact.ArtifactIsSigned</c> and the facts beside it.</remarks>
public sealed class ArtifactProvenance : ValueObject
{
    public string SourceRepository { get; private set; } = null!;

    /// <summary>The exact commit built. Not a branch, because branches move and commits do not.</summary>
    public string SourceCommit { get; private set; } = null!;

    /// <summary>The branch or tag the build was started from, for people to read.</summary>
    public string? SourceRef { get; private set; }

    /// <summary>The CI run that built it, to trace it back into the pipeline.</summary>
    public string? BuildRef { get; private set; }

    /// <summary>Where the signature attestation lives. Null until signing completes.</summary>
    public string? SignatureRef { get; private set; }

    /// <summary>Where the software bill of materials lives. Null until SBOM generation completes.</summary>
    public string? SbomRef { get; private set; }

    public bool IsSigned => SignatureRef is not null;
    public bool HasSbom => SbomRef is not null;

    // EF Core
    private ArtifactProvenance() { }

    public ArtifactProvenance(
        string sourceRepository,
        string sourceCommit,
        string? sourceRef = null,
        string? buildRef = null,
        string? signatureRef = null,
        string? sbomRef = null)
    {
        if (string.IsNullOrWhiteSpace(sourceRepository))
            throw new OrchestratorDomainException("Artifact provenance requires a source repository.");
        if (string.IsNullOrWhiteSpace(sourceCommit))
            throw new OrchestratorDomainException(
                "Artifact provenance requires the commit that was built — a branch name cannot " +
                "identify what is running, because branches move.");

        SourceRepository = sourceRepository.Trim();
        SourceCommit = sourceCommit.Trim();
        SourceRef = Normalize(sourceRef);
        BuildRef = Normalize(buildRef);
        SignatureRef = Normalize(signatureRef);
        SbomRef = Normalize(sbomRef);
    }

    public ArtifactProvenance WithSignature(string signatureRef) =>
        new(SourceRepository, SourceCommit, SourceRef, BuildRef, signatureRef, SbomRef);

    public ArtifactProvenance WithSbom(string sbomRef) =>
        new(SourceRepository, SourceCommit, SourceRef, BuildRef, SignatureRef, sbomRef);

    public override string ToString() => $"{SourceRepository}@{SourceCommit}";

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return SourceRepository;
        yield return SourceCommit;
        yield return SourceRef;
        yield return BuildRef;
        yield return SignatureRef;
        yield return SbomRef;
    }
}
