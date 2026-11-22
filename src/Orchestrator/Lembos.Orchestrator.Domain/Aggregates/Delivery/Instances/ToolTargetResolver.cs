using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>A target an environment's blueprint generated, flattened to what choosing one reads.</summary>
/// <param name="SlotName">The slot whose level generated it; null for the foundation's, shared by its slots.</param>
/// <param name="ParentRef">The registered target it is reached through.</param>
/// <param name="Method">How its parent's credential is exchanged for it.</param>
public sealed record GeneratedTarget(
    EntityRef TargetRef,
    ExecutionTargetType Type,
    string? SlotName,
    EntityRef ParentRef,
    CredentialMethod Method);

/// <summary>Where a level's tool works and what its module reaches, or why it cannot go anywhere.</summary>
/// <param name="Target">
/// The target the level's own tool works against; null for a module that reaches nothing and whose state the platform
/// keeps.
/// </param>
public sealed record ToolTargetResolution(EntityRef? Target, IReadOnlyList<ProviderTarget> Providers, string? Refusal)
{
    public bool IsRefused => Refusal is not null;

    public static ToolTargetResolution Found(EntityRef? target, IReadOnlyList<ProviderTarget> providers) =>
        new(target, providers, null);

    public static ToolTargetResolution Refused(string why) => new(null, [], why);
}

/// <summary>
/// Which targets a blueprint level's work reaches in one slot: the one under the key the level runs under, and one
/// for every provider configuration its module needs. Each is one of the targets the slot reaches, or the cluster its
/// environment's blueprint generated (ADR011).
/// </summary>
/// <remarks>
/// A domain service because the answer spans aggregates and belongs to none of them (ADR003). It works over what the
/// caller loaded, with flat records for the generated targets, so no aggregate of another module crosses in.
/// <para>
/// <b>No order is needed to break ties.</b> A key names one target in a slot, and a blueprint generates one cluster
/// per level. The slot level's cluster is preferred over the foundation's because it is the slot's own.
/// </para>
/// </remarks>
public static class ToolTargetResolver
{
    /// <param name="reaches">
    /// The targets the slot reaches: its binding, with each key its version names that it is not bound to yet
    /// (<c>SlotInstance.Reaching</c>).
    /// </param>
    public static ToolTargetResolution Resolve(
        string environmentName,
        SlotDefinition slot,
        IReadOnlyList<EnvironmentTarget> reaches,
        BlueprintTool tool,
        bool buildsCluster,
        IReadOnlyList<GeneratedTarget> generated)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(reaches);
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(generated);

        var where = $"Slot '{slot.Name}' of '{environmentName}'";

        (EntityRef TargetRef, EnvironmentTarget? Entry)? target = null;

        // A module whose state the platform keeps and that reaches nothing runs under no target, and opens no session.
        if (tool.RunsUnder is { } key && (target = Answer(key)) is null)
            return ToolTargetResolution.Refused(Unanswered(key));

        List<ProviderTarget> providers = [];

        foreach (var requirement in Requirements(tool))
        {
            if (requirement is not TargetedProviderRequirement { Key: var needed })
            {
                return ToolTargetResolution.Refused(
                    $"Its blueprint calls a module that needs {requirement} from {requirement.Source}, which nothing the "
                    + "platform reaches configures.");
            }

            if (Answer(needed) is not { } configured)
                return ToolTargetResolution.Refused(Unanswered(needed));

            providers.Add(new ProviderTarget(
                requirement.LocalName, requirement.Alias, configured.TargetRef, RegionFor(needed, configured.Entry)));
        }

        return ToolTargetResolution.Found(target?.TargetRef, providers);

        // The target under a key: the slot's entry, or — for the kubernetes its blueprint builds — that cluster.
        (EntityRef TargetRef, EnvironmentTarget? Entry)? Answer(TargetKey needed)
        {
            if (!EnvironmentVersion.IsBuilt(needed, buildsCluster))
                return reaches.FirstOrDefault(entry => entry.Key == needed) is { } entry ? (entry.TargetRef, entry) : null;

            var built = generated
                .Where(candidate => candidate.Type == needed.Type
                                    && (candidate.SlotName is null || candidate.SlotName == slot.Name)
                                    && EnvironmentVersion.ExchangedThrough(reaches, candidate.Method)?.TargetRef == candidate.ParentRef)
                .OrderBy(candidate => candidate.SlotName is null)
                .FirstOrDefault();

            return built is null ? null : (built.TargetRef, null);
        }

        string Unanswered(TargetKey needed) =>
            EnvironmentVersion.IsBuilt(needed, buildsCluster)
                ? $"{where} has no {needed} yet: its environment blueprint builds the cluster, and has not built it there."
                : $"{where} names no target for {needed}: its blueprint {tool.Needing(needed)}.";

        // The pin where the entry has one, else the slot's region wherever the provider takes one.
        string? RegionFor(TargetKey needed, EnvironmentTarget? entry) =>
            entry?.Region
            ?? (ExecutionTargetTypeRules.Of(needed.Type).TakesRegion
                ? slot.Dimensions.FirstOrDefault(dimension => dimension.Key == "region")?.Value
                : null);
    }

    /// <summary>
    /// What the level's module needs a target for: every provider it was read to reach that a target configures, and
    /// any provider that no target can configure, which refuses the work.
    /// </summary>
    private static IEnumerable<ProviderRequirement> Requirements(BlueprintTool tool) =>
        tool is ModuleTool { Providers: ProvidersRead read }
            ? read.Requirements.Where(requirement => requirement is TargetedProviderRequirement or UnsupportedProviderRequirement)
            : [];
}
