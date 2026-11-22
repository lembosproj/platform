using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// What a tool works from at an instance: one record per tool, holding only what that tool is handed (ADR012). An
/// instance step group's first step works it out.
/// </summary>
/// <remarks>
/// <b>Worked out once, never again.</b> A plan and the apply an approval releases days later work from the same
/// context. What the work did is answered by its record, not worked out again from a slot or a subject that may have
/// moved or been renamed since. A deployment keeps the context it was made with, and a teardown takes it.
/// </remarks>
public abstract record ToolContext : PolymorphicValueObject<BlueprintToolType>;

/// <summary>
/// What a module tool works from: where it keeps its subject's state, the address it keeps it at, and a target for
/// every provider configuration its module needs (ADR011). Each module tool has its own record that derives from it.
/// </summary>
public abstract record ModuleContext : ToolContext
{
    /// <param name="stateAddress">
    /// One per subject at its level in its slot (<see cref="States.StateAddressResolver"/>).
    /// </param>
    /// <param name="providers">
    /// A target for each provider configuration the module needs, with the region it is pinned to.
    /// </param>
    protected ModuleContext(TerraformState state, string stateAddress, IReadOnlyList<ProviderTarget>? providers)
    {
        ArgumentNullException.ThrowIfNull(state);

        State = state;
        StateAddress = string.IsNullOrWhiteSpace(stateAddress)
            ? throw new OrchestratorDomainException("A module keeps its state at an address, and none was given.")
            : stateAddress.Trim();
        Providers = providers ?? [];

        // One target per provider configuration, or a module would be handed two for one.
        if (Providers.GroupBy(provider => provider.ToString()).FirstOrDefault(group => group.Count() > 1) is { } twice)
            throw new OrchestratorDomainException($"More than one target is named for {twice.Key}.");
    }

    public TerraformState State { get; }

    public string StateAddress { get; }

    public IReadOnlyList<ProviderTarget> Providers { get; }

    public static ModuleContext For(ModuleTool tool, string stateAddress, IReadOnlyList<ProviderTarget>? providers) => tool switch
    {
        TerraformTool => new TerraformContext(tool.State, stateAddress, providers),
        OpenTofuTool => new OpenTofuContext(tool.State, stateAddress, providers),
        _ => throw new OrchestratorDomainException($"No module tool works from a context of {tool.Type}.")
    };

    /// <summary>Compares the providers item by item, which a record's own equality does not do for a list.</summary>
    public virtual bool Equals(ModuleContext? other) =>
        other is not null
        && Type == other.Type
        && State == other.State
        && StateAddress == other.StateAddress
        && Providers.SequenceEqual(other.Providers);

    public override int GetHashCode() =>
        Providers.Aggregate(HashCode.Combine(Type, State, StateAddress), HashCode.Combine);
}

public sealed record TerraformContext : ModuleContext
{
    public TerraformContext(TerraformState state, string stateAddress, IReadOnlyList<ProviderTarget>? providers = null)
        : base(state, stateAddress, providers)
    {
    }

    public override BlueprintToolType Type => BlueprintToolType.Terraform;
}

public sealed record OpenTofuContext : ModuleContext
{
    public OpenTofuContext(TerraformState state, string stateAddress, IReadOnlyList<ProviderTarget>? providers = null)
        : base(state, stateAddress, providers)
    {
    }

    public override BlueprintToolType Type => BlueprintToolType.OpenTofu;
}

/// <summary>
/// What Helm works from: the release its chart is installed as, and the namespace it is in. The Orchestrator decides
/// them, and the level's output mappings read them as <c>release.*</c> (ADR012).
/// </summary>
public sealed record HelmContext : ToolContext
{
    public HelmContext(string release, string @namespace)
    {
        Release = string.IsNullOrWhiteSpace(release)
            ? throw new OrchestratorDomainException("A chart is installed as a release, and this one names none.")
            : release.Trim();
        Namespace = string.IsNullOrWhiteSpace(@namespace)
            ? throw new OrchestratorDomainException($"Release '{Release}' is installed into a namespace, and names none.")
            : @namespace.Trim();
    }

    public override BlueprintToolType Type => BlueprintToolType.Helm;

    public string Release { get; }

    public string Namespace { get; }
}
