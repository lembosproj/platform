using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>What a tool works from at an instance. Each tool has its own shape and its own fragment (ADR012).</summary>
public abstract record ToolContextModel
{
    public abstract BlueprintToolType Type { get; }

    public static ToolContextModel From(ToolContext context) => context switch
    {
        TerraformContext terraform => new TerraformContextModel(
            TerraformStateModel.From(terraform.State),
            terraform.StateAddress,
            [.. terraform.Providers.Select(ProviderTargetDto.From)]),
        OpenTofuContext openTofu => new OpenTofuContextModel(
            TerraformStateModel.From(openTofu.State),
            openTofu.StateAddress,
            [.. openTofu.Providers.Select(ProviderTargetDto.From)]),
        HelmContext helm => new HelmContextModel(helm.Release, helm.Namespace),
        _ => throw new ArgumentOutOfRangeException(nameof(context), context.Type, "A tool with no context of its own.")
    };
}

/// <summary>What every module tool works from. One fragment reads it, whichever tool applies the module.</summary>
/// <param name="StateAddress">Where its state is kept. Each subject at its level in its slot has one address.</param>
/// <param name="Providers">A target for each provider configuration its module was given.</param>
public abstract record ModuleContextModel(
    TerraformStateModel State,
    string StateAddress,
    IReadOnlyList<ProviderTargetDto> Providers) : ToolContextModel;

public sealed record TerraformContextModel(
    TerraformStateModel State,
    string StateAddress,
    IReadOnlyList<ProviderTargetDto> Providers) : ModuleContextModel(State, StateAddress, Providers)
{
    public override BlueprintToolType Type => BlueprintToolType.Terraform;
}

public sealed record OpenTofuContextModel(
    TerraformStateModel State,
    string StateAddress,
    IReadOnlyList<ProviderTargetDto> Providers) : ModuleContextModel(State, StateAddress, Providers)
{
    public override BlueprintToolType Type => BlueprintToolType.OpenTofu;
}

/// <param name="Release">
/// The name its chart is installed under. Its output mappings read it as <c>release.name</c>.
/// </param>
public sealed record HelmContextModel(string Release, string Namespace) : ToolContextModel
{
    public override BlueprintToolType Type => BlueprintToolType.Helm;
}

/// <summary>A provider configuration a module was given, and the target that configures it (ADR011).</summary>
/// <param name="Key">The key as a module's providers map writes it, for example <c>aws.dns</c>.</param>
/// <param name="Region">
/// The region its provider is pinned to: the entry's region, else the slot's region. It is set only where the provider
/// takes a region.
/// </param>
public sealed record ProviderTargetDto(string Key, string LocalName, string? Alias, Guid TargetId, string? Region)
{
    public static ProviderTargetDto From(ProviderTarget provider) =>
        new(provider.ToString(), provider.LocalName, provider.Alias, provider.TargetRef.Id, provider.Region);
}
