using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// One provider configuration a module is given: the provider by its local name and alias as the module asks for it
/// (<c>aws.dns</c>, <c>azurerm</c>), the target that configures it, and the region it is pinned to when its provider
/// takes one (ADR011).
/// </summary>
public sealed record ProviderTarget
{
    public ProviderTarget(string localName, string? alias, EntityRef targetRef, string? region = null)
    {
        if (targetRef is null || targetRef.Type != InfrastructureEntityTypes.ExecutionTarget)
            throw new OrchestratorDomainException($"A provider is configured from an execution target, not '{targetRef?.Type}'.");

        LocalName = TerraformNames.Checked(localName, "A provider's local name");
        Alias = string.IsNullOrWhiteSpace(alias) ? null : TerraformNames.Checked(alias, $"An alias of provider '{LocalName}'");
        TargetRef = targetRef;
        Region = string.IsNullOrWhiteSpace(region) ? null : region.Trim();
    }

    public string LocalName { get; }

    public string? Alias { get; }

    public EntityRef TargetRef { get; }

    public string? Region { get; }

    /// <summary>As a module's <c>providers</c> map writes it — <c>aws.dns</c>.</summary>
    public override string ToString() => Alias is null ? LocalName : $"{LocalName}.{Alias}";
}
