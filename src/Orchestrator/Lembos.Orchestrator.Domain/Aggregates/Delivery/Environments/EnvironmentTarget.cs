using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

/// <summary>
/// One provider configuration that work in an environment reaches: a registered execution target, under the key a
/// module asks for it by, with the region its provider is pinned to where it takes one (ADR011).
/// </summary>
/// <remarks>
/// The target's type is stored with its reference because the key and every rule here follow from it. A target's
/// type never changes, so the copy cannot drift.
/// <para>
/// A region is pinned only where the provider takes one. Otherwise the region is the slot's <c>region</c> dimension,
/// which a module reads as <c>environment.slot.dimensions.region</c>. An account, a subscription or a project has no
/// region of its own.
/// </para>
/// </remarks>
public sealed record EnvironmentTarget
{
    public EnvironmentTarget(
        EntityRef targetRef,
        ExecutionTargetType type,
        string? alias = null,
        string? region = null)
    {
        if (targetRef is null || targetRef.Type != InfrastructureEntityTypes.ExecutionTarget)
            throw new OrchestratorDomainException($"An environment names execution targets, not '{targetRef?.Type}'.");

        TargetRef = targetRef;
        Key = new TargetKey(type, alias);
        Region = string.IsNullOrWhiteSpace(region) ? null : region.Trim();

        if (Region is not null && !ExecutionTargetTypeRules.Of(type).TakesRegion)
        {
            throw new OrchestratorDomainException(
                $"{Key} pins region '{Region}', but {Article.Before(ExecutionTargetTypeRules.Of(type).Provider)} provider takes no region: its resources say "
                + "where they go. A module reads the slot's as environment.slot.dimensions.region.");
        }
    }

    /// <summary>
    /// <paramref name="target"/> under its provider's own key, which a module declaring no alias reaches.
    /// </summary>
    public static EnvironmentTarget On(ExecutionTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new EnvironmentTarget(target.ToRef(), target.Type);
    }

    public EntityRef TargetRef { get; }

    public TargetKey Key { get; }

    public ExecutionTargetType Type => Key.Type;

    public string? Alias => Key.Alias;

    public string? Region { get; }

    /// <summary>Everything the entry decides, as a version's hashes hold it.</summary>
    public string Signature => string.Join('|', Key, TargetRef, Region ?? "-");

    public override string ToString() => $"{Key} → {TargetRef}";
}
