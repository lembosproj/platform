using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// A blueprint for a workload: a component or a resource, which is deployed into an environment (ADR005). Its versions
/// name the environment blueprints they run on (ADR014).
/// </summary>
public abstract class WorkloadBlueprint : Blueprint
{
    // EF Core
    protected WorkloadBlueprint() { }

    protected WorkloadBlueprint(
        QualifiedName name,
        BlueprintToolType tool,
        BlueprintType type,
        Guid ownerId,
        string? description,
        Guid? createdById)
        : base(name, tool, type, ownerId, description, createdById)
    {
    }

    /// <summary>
    /// <paramref name="blueprint"/> as a workload's blueprint. Refused for an environment blueprint, which runs on
    /// nothing.
    /// </summary>
    public static WorkloadBlueprint Of(Blueprint blueprint) =>
        blueprint as WorkloadBlueprint
        ?? throw new OrchestratorDomainException(
            $"'{blueprint.Name}' is an environment blueprint: it is what others run on, and runs on nothing itself.");

    // ── Versions ──

    /// <summary>
    /// Sets which fields a chart's drift check does not count in its objects, for a draft applied with Helm. The whole
    /// list replaces the one it had (ADR005). Only a workload has it, because what an environment blueprint builds is
    /// not checked for drift.
    /// </summary>
    public BlueprintVersion SetDraftDriftIgnores(Guid versionId, IReadOnlyList<ObjectDriftIgnore> ignores, Guid? modifiedByUserId) =>
        Amend<BlueprintVersion>(versionId, modifiedByUserId, version => version.IgnoreInDrift(ignores));

    /// <summary>
    /// Sets which attributes a module's drift check does not count in its resources, for a draft applied with a module
    /// tool. The whole list replaces the one it had (ADR005).
    /// </summary>
    public BlueprintVersion SetDraftDriftIgnores(Guid versionId, IReadOnlyList<ResourceDriftIgnore> ignores, Guid? modifiedByUserId) =>
        Amend<BlueprintVersion>(versionId, modifiedByUserId, version => version.IgnoreInDrift(ignores));

    /// <summary>
    /// Starts a draft with all its content at once, for code that builds a version in one step rather than section by
    /// section: the sample catalogue, a test.
    /// </summary>
    public WorkloadBlueprintVersion DraftNewVersion(
        string versionTag,
        BlueprintArtifactSource source,
        BlueprintTool? tool,
        string? description,
        Guid? createdByUserId,
        IEnumerable<InputDeclaration>? inputs = null,
        IEnumerable<OutputDeclaration>? outputs = null,
        IReadOnlyCollection<Guid>? runsOn = null) =>
        DraftWhole<WorkloadBlueprintVersion>(versionTag, source, tool, description, createdByUserId,
            (inputs ?? []).Select(input => ((EnvironmentLevel?)null, input)),
            (outputs ?? []).Select(output => ((EnvironmentLevel?)null, output)),
            version => version.SetRunsOn(runsOn ?? []));

    // ── Environment contracts (ADR014) ──

    /// <summary>
    /// Names the environment blueprints a version is designed against. The caller asks other aggregates whether each is
    /// an environment blueprint, and whether the version's reads fit what they publish. This only records the choice.
    /// </summary>
    public WorkloadBlueprintVersion SetDraftRunsOn(
        Guid versionId,
        IReadOnlyCollection<Guid> runsOn,
        Guid? modifiedByUserId) =>
        Amend<WorkloadBlueprintVersion>(versionId, modifiedByUserId, version => version.SetRunsOn(runsOn));

    // ── Rules only a workload's blueprint has ──

    /// <summary>
    /// What a version with inputs of its own asks of every spec author: the places left to the spec with no answer,
    /// which every spec must write, and those the blueprint answers and a spec may change (ADR014).
    /// </summary>
    private protected override string InputsNote(IReadOnlyList<InputDefinition> inputs)
    {
        if (inputs.Count == 0)
            return string.Empty;

        var places = inputs.SelectMany(input => input.Bindings)
            .Where(binding => binding.Provider == InputProvider.Spec)
            .Select(binding => binding.Expression is not null)
            .ToList();

        return (places.Count(answered => !answered), places.Count(answered => answered)) switch
        {
            (0, 0) => " The spec supplies none of them.",
            (0, var moves) => $" The spec supplies none, and may move {moves}.",
            (var must, 0) => $" The spec must supply {must}.",
            (var must, var moves) => $" The spec must supply {must}, and may move {moves}."
        };
    }
}

/// <summary>A blueprint for a component: what its spec's releases deploy into each slot it is placed on.</summary>
public sealed class ComponentBlueprint : WorkloadBlueprint
{
    // EF Core
    private ComponentBlueprint() { }

    public ComponentBlueprint(
        QualifiedName name,
        BlueprintToolType tool,
        Guid ownerId,
        string? description,
        Guid? createdById)
        : base(name, tool, BlueprintType.Component, ownerId, description, createdById)
    {
    }

    private protected override BlueprintVersion NewVersion(
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdByUserId) =>
        new ComponentBlueprintVersion(Id, versionTag, tool, description, createdByUserId);
}

/// <summary>A blueprint for a resource: what the work of its spec provisions in each slot it is placed on.</summary>
public sealed class ResourceBlueprint : WorkloadBlueprint
{
    // EF Core
    private ResourceBlueprint() { }

    public ResourceBlueprint(
        QualifiedName name,
        BlueprintToolType tool,
        Guid ownerId,
        string? description,
        Guid? createdById)
        : base(name, tool, BlueprintType.Resource, ownerId, description, createdById)
    {
    }

    private protected override BlueprintVersion NewVersion(
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdByUserId) =>
        new ResourceBlueprintVersion(Id, versionTag, tool, description, createdByUserId);
}
