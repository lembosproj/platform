using Lembos.Core;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// A blueprint for what an environment is built on: its landing zone, built once per environment, and what each slot
/// builds on top of it (ADR005). Only an environment blueprint builds at slots, generates execution targets, requires
/// dimensions of its slots, has inputs left to the environment, and answers for outputs it stopped publishing.
/// </summary>
public sealed class EnvironmentBlueprint : Blueprint
{
    // EF Core
    private EnvironmentBlueprint() { }

    public EnvironmentBlueprint(
        QualifiedName name,
        BlueprintToolType tool,
        Guid ownerId,
        string? description,
        Guid? createdById)
        : base(name, tool, BlueprintType.Environment, ownerId, description, createdById)
    {
    }

    /// <summary>
    /// <paramref name="blueprint"/> as an environment blueprint. Another type is refused with what only an environment
    /// blueprint does: <paramref name="onlyOneThat"/> finishes "Only an environment blueprint …".
    /// </summary>
    public static EnvironmentBlueprint Of(Blueprint blueprint, string onlyOneThat) =>
        blueprint as EnvironmentBlueprint
        ?? throw new OrchestratorDomainException(
            $"'{blueprint.Name}' is {Article.Before(blueprint.Type)} blueprint. Only an environment blueprint {onlyOneThat}.");

    // ── Versions ──

    /// <summary>Starts a draft with all its content at once, for the sample catalogue and tests.</summary>
    public EnvironmentBlueprintVersion DraftNewVersion(
        string versionTag,
        BlueprintArtifactSource source,
        BlueprintTool? tool,
        string? description,
        Guid? createdByUserId,
        BlueprintComposition? composition = null,
        IEnumerable<InputDeclaration>? inputs = null,
        IEnumerable<OutputDeclaration>? outputs = null,
        IEnumerable<DimensionDefinition>? dimensions = null,
        IEnumerable<InputDeclaration>? slotInputs = null,
        IEnumerable<OutputDeclaration>? slotOutputs = null) =>
        DraftWhole<EnvironmentBlueprintVersion>(versionTag, source, tool, description, createdByUserId,
            [
                .. (inputs ?? []).Select(input => ((EnvironmentLevel?)EnvironmentLevel.Foundation, input)),
                .. (slotInputs ?? []).Select(input => ((EnvironmentLevel?)EnvironmentLevel.Slot, input))
            ],
            [
                .. (outputs ?? []).Select(output => ((EnvironmentLevel?)EnvironmentLevel.Foundation, output)),
                .. (slotOutputs ?? []).Select(output => ((EnvironmentLevel?)EnvironmentLevel.Slot, output))
            ],
            version =>
            {
                version.UpdateComposition(composition);

                foreach (var dimension in dimensions ?? [])
                    version.SetDimension(dimension);
            });

    private protected override BlueprintVersion NewVersion(
        string versionTag,
        BlueprintTool tool,
        string? description,
        Guid? createdByUserId) =>
        new EnvironmentBlueprintVersion(Id, versionTag, tool, description, createdByUserId);

    // ── A draft, section by section ──

    /// <summary>
    /// Sets the slot level's tool, whether there is a slot level at all, and the targets. The slot source is not set
    /// here: like the version's own, it arrives through a check (<see cref="Blueprint.ProposeDraftSource"/>).
    /// </summary>
    /// <param name="slotChoice">How the slot level is applied. Null unpins it, keeping where its state lives.</param>
    public EnvironmentBlueprintVersion UpdateDraftComposition(
        Guid versionId,
        bool keepSlotLevel,
        ToolChoice? slotChoice,
        IReadOnlyList<TargetGeneration> generatesTargets,
        Guid? modifiedByUserId) =>
        Amend<EnvironmentBlueprintVersion>(versionId, modifiedByUserId, version =>
        {
            var slot = keepSlotLevel && version.SlotTool is { } kept
                ? slotChoice is null ? kept.Unpinned(ToolType) : kept.AppliedAs(slotChoice)
                : null;

            version.UpdateComposition(new BlueprintComposition(slot, generatesTargets));
        });

    /// <summary>
    /// Records what an environment blueprint version answers for a name it stopped publishing: a literal, or
    /// <c>outputs.&lt;name&gt;</c> of another output it publishes, at either level.
    /// </summary>
    public EnvironmentBlueprintVersion SetDraftOutputFallback(
        Guid versionId,
        string name,
        string written,
        Guid? modifiedByUserId)
    {
        var fallback = OutputFallback.Parse(name, written);
        return Amend<EnvironmentBlueprintVersion>(versionId, modifiedByUserId, version => version.SetOutputFallback(fallback));
    }

    public EnvironmentBlueprintVersion RemoveDraftOutputFallback(Guid versionId, string name, Guid? modifiedByUserId) =>
        Amend<EnvironmentBlueprintVersion>(versionId, modifiedByUserId, version => version.RemoveOutputFallback(name));

    /// <summary>Requires a dimension of every slot that an environment built from this version has.</summary>
    public EnvironmentBlueprintVersion SetDraftDimension(Guid versionId, string name, string? description, Guid? modifiedByUserId)
    {
        var dimension = new DimensionDefinition(name, description);
        return Amend<EnvironmentBlueprintVersion>(versionId, modifiedByUserId, version => version.SetDimension(dimension));
    }

    /// <summary>
    /// Removes a required dimension. The caller checks whether the version's own reads still fit, with the rest of its
    /// contract.
    /// </summary>
    public EnvironmentBlueprintVersion RemoveDraftDimension(Guid versionId, string name, Guid? modifiedByUserId) =>
        Amend<EnvironmentBlueprintVersion>(versionId, modifiedByUserId, version => version.RemoveDimension(name));

    // ── Rules only an environment blueprint has ──

    /// <summary>An environment version answers its own blueprint's inputs, so any of them may be left to it.</summary>
    private protected override IEnumerable<string> ProviderProblems(string name, IEnumerable<InputBinding> bindings) => [];

    /// <summary>Each environment version declares what its blueprint leaves to it.</summary>
    private protected override IEnumerable<string> OutputProblems(string name, OutputSource? source) => [];

    /// <summary>
    /// Everything in an environment blueprint's version is at one of its two levels, and a write names it.
    /// </summary>
    private protected override void EnsureLevelFits(EnvironmentLevel? level)
    {
        if (level is null)
        {
            throw new OrchestratorDomainException(
                $"'{Name}' is an environment blueprint, built at two levels: say which, Foundation or Slot.");
        }
    }

    private protected override IReadOnlyList<EnvironmentLevel?> Levels => [EnvironmentLevel.Foundation, EnvironmentLevel.Slot];

    private protected override string Where(EnvironmentLevel? level) =>
        level == EnvironmentLevel.Slot ? "an environment blueprint's slot level" : "an environment blueprint's foundation";

    private protected override bool BuildsCluster(BlueprintVersion version) =>
        ((EnvironmentBlueprintVersion)version).Generates(ExecutionTargetType.KubernetesCluster);

    private protected override IEnumerable<ReadinessItem> ReadinessOfTypeContent(BlueprintVersion version)
    {
        var environmentVersion = (EnvironmentBlueprintVersion)version;

        if (environmentVersion.Dimensions.Count > 0)
        {
            yield return new ReadinessItem(BlueprintSections.Dimensions, ReadinessStatus.Ready, environmentVersion.Dimensions.Count == 1
                ? "1 dimension, required of every slot."
                : $"{environmentVersion.Dimensions.Count} dimensions, required of every slot.");
        }

        if (environmentVersion.OutputFallbacks.Count > 0)
        {
            yield return new ReadinessItem(BlueprintSections.Fallbacks, ReadinessStatus.Ready, environmentVersion.OutputFallbacks.Count == 1
                ? "1 fallback."
                : $"{environmentVersion.OutputFallbacks.Count} fallbacks.");

            foreach (var item in Blocked(BlueprintSections.Fallbacks, FallbackStandProblems(environmentVersion)))
                yield return item;
        }
    }

    /// <summary>
    /// Checks that every fallback answers a name the version no longer publishes, and reads one it still does. Either
    /// may have changed since the fallback was written: an output renamed or removed, or a slot level dropped.
    /// </summary>
    private static IEnumerable<string> FallbackStandProblems(EnvironmentBlueprintVersion version)
    {
        foreach (var fallback in version.OutputFallbacks)
        {
            if (version.Publishes(fallback.Name))
                yield return $"'{fallback.Name}' is published again, so its fallback would be a second answer. Remove the fallback.";

            if (fallback.ReadsOutput is { } reads && !version.Publishes(reads))
                yield return $"'{fallback.Name}' falls back to outputs.{reads}, which this version no longer publishes.";
        }
    }
}
