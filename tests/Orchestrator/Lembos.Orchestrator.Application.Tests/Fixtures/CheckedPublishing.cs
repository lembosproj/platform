using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

// In the aggregate's own namespace, so every test that already sees Blueprint sees this without a using.
namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Publishes a version the way the platform now must: drafted, checked, then published.
/// </summary>
/// <remarks>
/// A test about what a published version does is not a test about the check, so this records the artifact as
/// found and gets out of the way. The tests of the check itself — <c>BlueprintCheckTests</c> — draft, record and
/// publish by hand.
/// <para>
/// Where a Terraform level keeps its state is not what these tests are about either: one that names none keeps it
/// under <c>aws</c>, the key the environments they run in name.
/// </para>
/// </remarks>
internal static class CheckedPublishing
{
    /// <summary>A version holding only what every type of blueprint's versions hold.</summary>
    public static BlueprintVersion PublishNewVersion(
        this Blueprint blueprint,
        string versionTag,
        BlueprintArtifactSource source,
        BlueprintTool? tool,
        IEnumerable<InputDeclaration>? inputs,
        IEnumerable<OutputDeclaration>? outputs,
        string? pinnedDigest,
        string? description,
        Guid? publishedByUserId)
    {
        var pinned = Pinned(source, pinnedDigest);
        var applied = Applied(blueprint, tool);

        BlueprintVersion version = blueprint is EnvironmentBlueprint environment
            ? environment.DraftNewVersion(
                versionTag, pinned, applied, description, publishedByUserId, inputs: inputs, outputs: outputs)
            : WorkloadBlueprint.Of(blueprint).DraftNewVersion(
                versionTag, pinned, applied, description, publishedByUserId, inputs, outputs);

        return Checked(blueprint, version, source, pinnedDigest, publishedByUserId);
    }

    /// <summary>An environment blueprint's version, with what only it builds beyond its foundation.</summary>
    public static EnvironmentBlueprintVersion PublishNewVersion(
        this EnvironmentBlueprint blueprint,
        string versionTag,
        BlueprintArtifactSource source,
        BlueprintTool? tool,
        IEnumerable<InputDeclaration>? inputs,
        IEnumerable<OutputDeclaration>? outputs,
        string? pinnedDigest,
        string? description,
        Guid? publishedByUserId,
        BlueprintComposition? composition = null,
        IEnumerable<DimensionDefinition>? dimensions = null,
        IEnumerable<InputDeclaration>? slotInputs = null,
        IEnumerable<OutputDeclaration>? slotOutputs = null)
    {
        var version = blueprint.DraftNewVersion(
            versionTag,
            Pinned(source, pinnedDigest),
            Applied(blueprint, tool),
            description,
            publishedByUserId,
            composition is { SlotTool: { } slot } ? composition with { SlotTool = KeepingState(slot) } : composition,
            inputs,
            outputs,
            dimensions,
            slotInputs,
            slotOutputs);

        return Checked(blueprint, version, source, pinnedDigest, publishedByUserId);
    }

    private static BlueprintArtifactSource Pinned(BlueprintArtifactSource source, string? pinnedDigest) =>
        string.IsNullOrWhiteSpace(pinnedDigest) ? source : source.WithDigest(pinnedDigest);

    private static BlueprintTool Applied(Blueprint blueprint, BlueprintTool? tool) =>
        KeepingState(tool ?? BlueprintTool.For(new ToolChoice(blueprint.ToolType)));

    private static TVersion Checked<TVersion>(
        Blueprint blueprint,
        TVersion version,
        BlueprintArtifactSource source,
        string? pinnedDigest,
        Guid? publishedByUserId)
        where TVersion : BlueprintVersion
    {
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, message: null,
            resolvedDigest: pinnedDigest ?? source.Digest ?? "sha256:checked", DateTimeOffset.UtcNow);
        blueprint.PublishVersion(version.Id, publishedByUserId);

        return version;
    }

    /// <summary><paramref name="tool"/>, keeping its state in S3 under <c>aws</c> where Lembos would keep it.</summary>
    public static BlueprintTool KeepingState(BlueprintTool tool) =>
        tool is TerraformTool { State: PlatformState } terraform
            ? new TerraformTool(terraform.Source, terraform.Version, terraform.Providers, new S3State(TargetKey.Parse("aws")))
            : tool;
}
