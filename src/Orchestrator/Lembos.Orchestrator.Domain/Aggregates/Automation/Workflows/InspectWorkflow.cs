using Lembos.Core;
using Lembos.Core.Automation;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>An import an inspect carries: which kinds, from which source, and who asked for it.</summary>
/// <param name="ForSource">The source it was asked for, so a reading of another one never applies it.</param>
public sealed record InspectImport(bool Inputs, bool Outputs, string ForSource, Guid? RequestedById)
{
    public string Kinds => Inputs && Outputs ? "inputs and outputs" : Inputs ? "inputs" : "outputs";
}

/// <summary>
/// Reads what a draft level's source declares — a module's inputs, outputs and providers, a chart's values — onto its
/// <see cref="SourceInterface"/>, and imports it into the draft where an author asked (ADR018).
/// </summary>
/// <remarks>
/// Its fetch records only the digest it read at. Whether the artifact is available is the check's to record.
/// </remarks>
public abstract class InspectWorkflow : Workflow
{
    /// <summary>Group keys, which the worker's inspect reads to know what each group asks.</summary>
    public static class GroupKeys
    {
        public const string Read = "read";
    }

    public static class StepKeys
    {
        public const string Fetch = "fetch";
        public const string Read = "read";
        public const string Record = "record";
        public const string Import = "import";
    }

    /// <summary>The version whose level is read, held here so the worker reads it without its subject.</summary>
    public Guid BlueprintVersionId { get; private set; }

    /// <summary>Which of an environment blueprint's levels; null for a workload's version, which has none.</summary>
    public EnvironmentLevel? Level { get; private set; }

    /// <summary>The import it carries, copied from the ask when it was made; null when none was asked.</summary>
    public InspectImport? Import { get; private set; }

    // EF Core
    protected InspectWorkflow() { }

    private protected InspectWorkflow(
        WorkflowType type,
        SourceInterface subject,
        string artifact,
        BlueprintArtifactSource source,
        InspectImport? import,
        Guid? createdById)
        : base(type, subject.ToRef(), [Lay(artifact, source, publishesOutputs: type == WorkflowType.InspectModule, import)], createdById)
    {
        BlueprintVersionId = subject.BlueprintVersionId;
        Level = subject.Level;
        Import = import;
    }

    /// <summary>
    /// An inspect of the level's source, for the tool its level is applied with. Its fetch step is labelled with the
    /// source as the tool names it now, and it carries the import that was asked for.
    /// </summary>
    public static InspectWorkflow For(SourceInterface subject, BlueprintTool tool, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(tool);

        var source = tool.Source
                     ?? throw new OrchestratorDomainException("The level names no source yet, so there is nothing to read.");

        return tool.Type switch
        {
            var type when type.IsModuleTool() => new InspectModuleWorkflow(subject, source, subject.PendingImport, createdById),
            BlueprintToolType.Helm => new InspectChartWorkflow(subject, source, subject.PendingImport, createdById),
            _ => throw new OrchestratorDomainException($"No inspect reads {Article.Before(tool.Type)} level.")
        };
    }

    /// <summary>Why the import step does nothing in this inspect, or null where it was asked.</summary>
    public string? ImportInactive => Import is null ? "No import was asked for." : null;

    private static InspectStepGroup Lay(string artifact, BlueprintArtifactSource source, bool publishesOutputs, InspectImport? import) =>
        new(GroupKeys.Read, $"The {artifact}",
        [
            new Step(StepKeys.Fetch, WorkflowStepType.FetchArtifact, FetchLabel.Of(source)),
            new Step(StepKeys.Read, WorkflowStepType.ReadInterface,
                publishesOutputs ? "Read what it takes and publishes" : "Read what it takes", [StepKeys.Fetch]),
            new Step(StepKeys.Record, WorkflowStepType.RecordInterface, "Record what was read", [StepKeys.Read]),
            new Step(StepKeys.Import, WorkflowStepType.ImportInterface,
                import is null ? "Import into the draft" : $"Import its {import.Kinds} into the draft", [StepKeys.Record])
        ]);
}

/// <summary>A Terraform module's inspect: its variables, outputs and the providers it needs.</summary>
public sealed class InspectModuleWorkflow : InspectWorkflow
{
    // EF Core
    private InspectModuleWorkflow() { }

    internal InspectModuleWorkflow(SourceInterface subject, BlueprintArtifactSource source, InspectImport? import, Guid? createdById)
        : base(WorkflowType.InspectModule, subject, "module", source, import, createdById)
    {
    }
}

/// <summary>A Helm chart's inspect: its top-level values, which are the only inputs a chart has.</summary>
public sealed class InspectChartWorkflow : InspectWorkflow
{
    // EF Core
    private InspectChartWorkflow() { }

    internal InspectChartWorkflow(SourceInterface subject, BlueprintArtifactSource source, InspectImport? import, Guid? createdById)
        : base(WorkflowType.InspectChart, subject, "chart", source, import, createdById)
    {
    }
}
