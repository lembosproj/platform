using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Helm.Workflows;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// What an instance step group's tool work was asked for with: what the group was laid out with, and what its first
/// step resolved. Preparing the work starts from this.
/// </summary>
/// <param name="ToolContext">
/// What its tool works from — state, address and providers, or a release — as it was resolved.
/// </param>
/// <param name="ExecutionTargetId">
/// Where its tool works. Null for a module that reaches nothing and whose state the platform keeps.
/// </param>
/// <param name="SlotLevel">
/// Whether it applies an environment blueprint's slot level rather than the version's own.
/// </param>
/// <param name="EnvironmentVersionId">
/// The version it was pinned to. Null for work that acts on the version in force.
/// </param>
/// <param name="Mark">What marks everything the work installs as its instance's.</param>
/// <param name="Imports">What a person adopted, which a module imports into its state before it plans (ADR012).</param>
/// <param name="Redeploys">Whether it redeploys the version in force, so a chart's diff counts drift too (ADR012).</param>
internal sealed record ToolWorkRequest(
    ToolWork Work,
    BlueprintToolType Tool,
    IToolContextFields? ToolContext,
    Guid? ExecutionTargetId,
    Guid BlueprintVersionId,
    bool SlotLevel,
    Guid EnvironmentId,
    Guid? EnvironmentVersionId,
    string SlotName,
    bool IsPreview,
    bool Destroy,
    InstanceMark Mark,
    IReadOnlyList<ModuleImport>? Imports = null,
    bool Redeploys = false);

/// <summary>What a tool's work is called with, as the Orchestrator resolved it (ADR014).</summary>
/// <param name="Unresolved">
/// References that no value was available for yet. They are left out rather than refused.
/// </param>
/// <param name="Extractions">
/// The objects that a chart's extract outputs read once it is installed. None for a module.
/// </param>
internal sealed record WorkInputs(
    string ValuesJson,
    IReadOnlyList<string> OutputNames,
    IReadOnlyList<string> Unresolved,
    IReadOnlyList<ObjectExtraction> Extractions);

/// <summary>
/// What preparing a tool's work reads before its tool's preparer is asked: what the work was asked for with, what it
/// goes into, the level it applies and what it is called with.
/// </summary>
/// <remarks>
/// Read by one activity, so each preparer works from one combination that existed. The work chooses the module or
/// chart, its level chooses the target, recorded when the work was asked for, and all of them together choose the
/// values.
/// </remarks>
/// <param name="SlotInstanceId">
/// The slot's realisation, which must exist for a chart to install into it. Null where none exists.
/// </param>
/// <param name="Target">
/// Where its tool works. Null for a module that reaches nothing and whose state the platform keeps.
/// </param>
/// <param name="ToolVersion">The build its level pins; null where it takes the fleet's default.</param>
/// <param name="Region">The slot's region, then the state bucket's, then the account's own partition's.</param>
/// <param name="Tool">
/// The level's tool as the work read it. It holds what only that tool says, such as what its drift check does not
/// count.
/// </param>
/// <param name="Extractions">
/// The objects that a chart's extract outputs read once it is installed. None for a module.
/// </param>
internal sealed record ToolPreparationContext(
    ToolWorkRequest Request,
    string EnvironmentName,
    Guid? SlotInstanceId,
    IGetExecutionTargetForToolWork_ExecutionTarget? Target,
    string BlueprintName,
    string? ToolVersion,
    ArtifactCoordinate Source,
    string? Region,
    string ValuesJson,
    IReadOnlyList<string> OutputNames,
    IBlueprintToolFields? Tool = null,
    IReadOnlyList<ObjectExtraction>? Extractions = null);

/// <summary>
/// What a tool's preparation came to: what its fleet's tool works from, or a reason why the work cannot be carried out.
/// </summary>
internal sealed record ToolPreparationReport(ToolWorkContext? Context, string? Refusal)
{
    public static ToolPreparationReport Prepared(ToolWorkContext context) => new(context, null);

    public static ToolPreparationReport Refused(string reason) => new(null, reason);
}

/// <summary>
/// One tool's half of preparing its work, beside the executor that carries the work out (ADR012). It makes what its
/// tool works from, out of what the work recorded and what preparation read.
/// </summary>
/// <remarks>
/// It needs no binary, but it runs where its tool runs, beside the executor that takes what it makes.
/// <see cref="WorkPreparer"/> reads what every tool shares — the slot, the target, the module or chart, the values —
/// once, before this runs.
/// </remarks>
internal interface IToolPreparer
{
    BlueprintToolType ToolType { get; }

    ToolPreparationReport Prepare(ToolPreparationContext work);
}
