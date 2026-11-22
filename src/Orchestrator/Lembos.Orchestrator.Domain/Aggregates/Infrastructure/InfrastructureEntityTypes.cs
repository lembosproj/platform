namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure;

/// <summary>
/// Type identifiers for the Infrastructure aggregates, as they appear in <see cref="SeedWork.EntityRef.Type"/> and
/// <see cref="SeedWork.IDomainEvent.EntityType"/>.
/// </summary>
public static class InfrastructureEntityTypes
{
    public const string Blueprint = "blueprint";

    /// <remarks>
    /// Anything runnable points at the version, not the blueprint, because a tool step runs a pinned version. A ref to
    /// the blueprint alone would mean "whatever is current", and a new publish would silently change what a realised
    /// environment is built from.
    /// </remarks>
    public const string BlueprintVersion = "blueprint-version";

    public const string ExecutionTarget = "execution-target";

    public const string Credential = "credential";

    public const string Artifact = "artifact";

    /// <summary>
    /// What a blueprint version's module declares, read from the artifact. It is staging, never content (ADR018).
    /// </summary>
    public const string SourceInterface = "source-interface";
}
