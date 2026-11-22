using Lembos.Core.Infrastructure;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>What one fetch of a level's artifact found, as a check reports it.</summary>
public sealed record ArtifactFound(BlueprintVersionAvailability Availability, string? Message);
