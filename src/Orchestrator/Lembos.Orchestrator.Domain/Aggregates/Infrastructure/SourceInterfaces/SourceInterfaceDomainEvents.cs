using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;

/// <summary>The events in this file are a reading's transitions, not its batches.</summary>
/// <remarks>
/// A reading arrives from the worker in batches. A batch that completes nothing is not worth an audit entry, and the
/// draft builder shows a reading's outcome, not its progress (ADR013).
/// </remarks>
public record SourceInterfaceReadingStartedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string? Level,
    string Digest) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.SourceInterface;
    public string EventName => "source-interface-reading-started";

    public string Describe() => $"Started reading {SourceInterfaceWording.Of(Level)}";
}

public record SourceInterfaceReadDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string? Level,
    string Digest,
    int Inputs,
    int Outputs) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.SourceInterface;
    public string EventName => "source-interface-read";

    public string Describe() =>
        $"Read {SourceInterfaceWording.Of(Level)}: {Count(Inputs, "input")} and {Count(Outputs, "output")}";
}

public record SourceInterfaceUnreadableDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string? Level,
    string Digest,
    string Message) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.SourceInterface;
    public string EventName => "source-interface-unreadable";

    public string Describe() => Because($"Could not read {SourceInterfaceWording.Of(Level)}", Excerpt(Message));
}

public record SourceInterfaceImportRequestedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string? Level,
    string Source,
    bool Inputs,
    bool Outputs) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.SourceInterface;
    public string EventName => "source-interface-import-requested";

    public string Describe() =>
        $"Import of {(Inputs && Outputs ? "inputs and outputs" : Inputs ? "inputs" : "outputs")} from "
        + $"{SourceInterfaceWording.Of(Level)} requested";
}

/// <summary>Dispatched: a reading is due, because a check found the draft's artifact or somebody asked.</summary>
public record SourceInterfaceReadRequestedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string? Level) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.SourceInterface;
    public string EventName => "source-interface-read-requested";

    public string Describe() => $"Reading of {SourceInterfaceWording.Of(Level)} requested";
}

/// <summary>
/// An inspect ended without an answer, because it could not read or there was nothing to read. The ask is closed, an
/// import's ask with it, and the last reading stays. A person decides whether to ask again (ADR018).
/// </summary>
public record SourceInterfaceReadRequestClosedDomainEvent(
    Guid EntityId,
    Guid BlueprintVersionId,
    string? Level) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.SourceInterface;
    public string EventName => "source-interface-read-request-closed";

    public string Describe() => $"Reading of {SourceInterfaceWording.Of(Level)} ended unanswered";
}

/// <summary>How a reading's events name what was read.</summary>
internal static class SourceInterfaceWording
{
    /// <summary>
    /// <c>the slot level's interface</c>, or <c>the interface</c> for a workload's version, which has no levels.
    /// </summary>
    public static string Of(string? level) =>
        string.IsNullOrWhiteSpace(level) ? "the interface"
        : level == nameof(EnvironmentLevel.Slot) ? "the slot level's interface"
        : "the foundation's interface";
}
