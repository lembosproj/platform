using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

/// <summary>
/// The name a module asks for a provider configuration by: the provider, and an alias when it takes several of one,
/// such as <c>aws</c> or <c>aws.network</c> (ADR011).
/// </summary>
/// <remarks>
/// A class and not a struct, so every key went through the constructor. A struct's default would be a key nobody wrote.
/// </remarks>
public sealed record TargetKey
{
    /// <summary>A cluster without an alias: what a module's <c>kubernetes</c> provider and a chart reach.</summary>
    public static readonly TargetKey Cluster = new(ExecutionTargetType.KubernetesCluster);

    public TargetKey(ExecutionTargetType type, string? alias = null)
    {
        if (!Enum.IsDefined(type))
            throw new OrchestratorDomainException($"Invalid execution target type '{type}'.");

        Type = type;
        Alias = string.IsNullOrWhiteSpace(alias) ? null : TerraformNames.Checked(alias, $"An alias for {ExecutionTargetTypeRules.Of(type).Provider}");
    }

    public ExecutionTargetType Type { get; }

    public string? Alias { get; }

    public string Provider => ExecutionTargetTypeRules.Of(Type).Provider;

    public override string ToString() => Alias is null ? Provider : $"{Provider}.{Alias}";

    /// <summary>
    /// A key as it is written, such as <c>aws.network</c>. The refusal of an unknown provider lists the accepted ones.
    /// </summary>
    public static TargetKey Parse(string written)
    {
        var trimmed = written?.Trim() ?? string.Empty;
        var dot = trimmed.IndexOf('.');
        var provider = dot < 0 ? trimmed : trimmed[..dot];

        var type = ExecutionTargetTypeRules.ForProvider(provider)?.Type
            ?? throw new OrchestratorDomainException(
                $"'{written}' names no provider a target serves. Accepted: {string.Join(", ", ExecutionTargetTypeRules.Providers)}.");

        return new TargetKey(type, dot < 0 ? null : TerraformNames.Checked(trimmed[(dot + 1)..], $"The alias in '{written}'"));
    }
}
