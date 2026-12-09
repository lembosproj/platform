using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

/// <summary>One input as a module declares it — a Terraform variable, a chart's top-level value.</summary>
/// <param name="TypeSchema">
/// A JSON Schema fragment for the input alone. Deeper objects are cut off when it is recorded.
/// </param>
/// <param name="Default">What the module uses when nothing is sent, as JSON.</param>
public sealed record ObservedInputDto(
    string Name,
    int Order,
    string? TypeSchema = null,
    bool Required = false,
    string? Description = null,
    string? Default = null);

/// <summary>One output as a module declares it — a Terraform <c>output</c> block.</summary>
public sealed record ObservedOutputDto(
    string Name,
    int Order,
    string? TypeSchema = null,
    string? Description = null,
    bool Sensitive = false);

/// <summary>
/// One provider configuration a module needs from its caller: by local name, and by alias where it takes several.
/// </summary>
/// <param name="Source">
/// As the module declares it — <c>hashicorp/aws</c> — or as Terraform implies it from the name.
/// </param>
/// <param name="ConfiguredByModule">Whether the module configures it in a provider block of its own.</param>
public sealed record ObservedProviderDto(string LocalName, string Source, string? Alias = null, bool ConfiguredByModule = false);

/// <summary>
/// Records what an inspect found of a draft level's source, in parts (ADR018). Every part carries the fetch, the
/// reading and a batch of rows. The last part ends the reading, and imports it when an import was asked for.
/// </summary>
/// <remarks>
/// Each part moves its inspect's steps, and a part already recorded changes nothing, so the activity's retries are
/// safe (ADR007). Only the part that finds the <c>read</c> step still open begins the reading.
/// </remarks>
/// <param name="GroupExecutionId">
/// The inspect's group execution. Its workflow says what the inspect reads, and for whom.
/// </param>
/// <param name="ReadFrom">The coordinate fetched, as the level's source names it.</param>
/// <param name="FetchStatus">A <c>BlueprintVersionAvailability</c>: what fetching the source found.</param>
/// <param name="Digest">What the coordinate resolved to, when it was fetched.</param>
/// <param name="Unreadable">Why the fetched source's interface could not be read, in place of any rows.</param>
/// <param name="PublishesOutputs">
/// Whether the tool reports outputs of its own. A Terraform module does, and a chart never does.
/// </param>
/// <param name="ExpectedInputs">How many inputs the reading found. The last part is checked against this count.</param>
/// <param name="ExpectedOutputs">
/// How many outputs the reading found. The last part is checked against this count.
/// </param>
/// <param name="Providers">The provider configurations the module needs, all of them, with every part (ADR011).</param>
/// <param name="Batch">Which part this is, from zero.</param>
/// <param name="Batches">How many parts the reading is sent in. One when it has no rows.</param>
[RequiresPermission(InternalPermissionNames.Checks.Record)]
public sealed record RecordSourceInterfaceCommand(
    Guid GroupExecutionId,
    BlueprintArtifactSourceInput ReadFrom,
    string FetchStatus,
    string? Digest = null,
    string? FetchMessage = null,
    string? Unreadable = null,
    bool PublishesOutputs = false,
    int ExpectedInputs = 0,
    int ExpectedOutputs = 0,
    IReadOnlyList<ObservedProviderDto>? Providers = null,
    int Batch = 0,
    int Batches = 1,
    IReadOnlyList<ObservedInputDto>? Inputs = null,
    IReadOnlyList<ObservedOutputDto>? Outputs = null) : ICommand<RecordSourceInterfaceCommand>;

internal sealed class RecordSourceInterfaceCommandHandler(
    IBlueprintRepository blueprints,
    ISourceInterfaceRepository observations,
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    IWorkloadInstanceReader workloadInstances,
    IEnvironmentInstanceReader environmentInstances,
    ICurrentPrincipal principal) : IRequestHandler<RecordSourceInterfaceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordSourceInterfaceCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.PrincipalId;
        var (execution, workflow) = await WorkflowStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, InspectWorkflow.StepKeys.Record), executions, workflows,
            cancellationToken);

        if (workflow is not InspectWorkflow inspect)
            throw new OrchestratorDomainException($"Group execution '{execution.Id}' is not of an inspect.");

        var observation = await observations.GetByIdAsync(inspect.Subject.Id, cancellationToken)
                          ?? throw new NotFoundException("Source interface", inspect.Subject.Id);
        var blueprint = await blueprints.GetAsync(observation.BlueprintId, cancellationToken);
        var version = blueprint?.FindVersion(observation.BlueprintVersionId);
        var steps = new InspectStepContext(execution, inspect, actorId);

        // Gone or published since the inspect was made: nothing is read into it, and nothing imported.
        if (version is null)
        {
            steps.EndUnread("The version was discarded before its source was read.", "the version was discarded");
            return observation.Id;
        }

        if (version.Status != VersionStatus.Draft)
        {
            steps.EndUnread(
                $"Version '{version.VersionTag}' was published first; its interface is frozen with the rows it has.",
                $"version '{version.VersionTag}' was published first");
            return observation.Id;
        }

        var readFrom = BlueprintArtifactSourceMapping.ToSource(request.ReadFrom);
        var fetched = RequestMapping.ToEnum<BlueprintVersionAvailability>(request.FetchStatus, "availability status");
        steps.Complete(InspectWorkflow.StepKeys.Fetch, new FetchArtifactReport(fetched, request.FetchMessage, request.Digest));

        if (fetched != BlueprintVersionAvailability.Available || request.Digest is not { } digest)
        {
            steps.EndUnread(
                "Nothing was fetched to read.",
                $"the source could not be fetched ({fetched}){(request.FetchMessage is { } why ? $": {why}" : "")}");
            return observation.Id;
        }

        // ── Read ── begun by the first part to arrive; one sent again finds its step ended.
        if (!steps.HasEnded(InspectWorkflow.StepKeys.Read))
        {
            if (request.Unreadable is { } unreadable)
            {
                observation.MarkUnreadable(readFrom, digest, unreadable, actorId);
            }
            else
            {
                observation.Begin(
                    readFrom, digest, request.PublishesOutputs, actorId,
                    (request.Providers ?? []).Select(provider =>
                        ProviderRequirement.For(provider.LocalName, provider.Source, provider.Alias, provider.ConfiguredByModule)));
            }

            steps.Complete(InspectWorkflow.StepKeys.Read, request.Unreadable is { } why
                ? new ReadInterfaceReport(SourceInterfaceState.Unreadable, why)
                : new ReadInterfaceReport(
                    SourceInterfaceState.Read, null, request.ExpectedInputs, request.ExpectedOutputs, request.Providers?.Count ?? 0));
        }

        var updatesBlueprint = false;

        if (observation.State == SourceInterfaceState.Unreadable)
        {
            steps.Pass(InspectWorkflow.StepKeys.Record, "Nothing was read to record.");
            steps.EndImport(new ImportInterfaceReport(false, $"Nothing was imported: {observation.Message}"));
            updatesBlueprint = RecordProviders(blueprint!, version, observation, actorId);
        }
        else
        {
            // ── Record ──
            observation.Append(
                digest,
                (request.Inputs ?? []).Select(input => new ObservedInput(
                    input.Name, input.Order, input.TypeSchema, input.Required, input.Description, input.Default)),
                (request.Outputs ?? []).Select(output => new ObservedOutput(
                    output.Name, output.Order, output.TypeSchema, output.Description, output.Sensitive)),
                actorId);

            if (request.Batch + 1 < request.Batches)
            {
                steps.Progress(request.Batch + 1, request.Batches);
            }
            else
            {
                var counted = (ReadInterfaceReport)execution.FindStep(InspectWorkflow.StepKeys.Read)!.Report!;
                observation.Finish(digest, counted.Inputs, counted.Outputs, actorId);
                steps.Complete(InspectWorkflow.StepKeys.Record, new RecordInterfaceReport(request.Batches, request.Batches));

                updatesBlueprint = RecordProviders(blueprint!, version, observation, actorId);

                if (inspect.Import is { } import && !steps.HasEnded(InspectWorkflow.StepKeys.Import))
                {
                    var reported = import.Outputs
                        ? await ReportedOutputTypes.ForAsync(
                            blueprint!, observation.Level, workloadInstances, environmentInstances, cancellationToken)
                        : null;
                    steps.EndImport(InspectImports.Apply(blueprint!, observation, import, reported));
                    updatesBlueprint = true;
                }
            }
        }

        if (updatesBlueprint)
            blueprints.Update(blueprint!);

        observations.Update(observation);
        return observation.Id;
    }

    // What the module needs is not imported: a finished reading of the source the level names now is written to the
    // draft as it is, whoever asked for what (ADR011).
    private static bool RecordProviders(Blueprint blueprint, BlueprintVersion version, SourceInterface observation, Guid? actorId) =>
        observation.ProviderReading is { } providers
        && providers.Describes(version.ToolAt(observation.Level)?.Source)
        && blueprint.RecordDraftProviders(version.Id, observation.Level, providers, actorId);
}

/// <summary>
/// Moves an inspect's steps as its recording arrives, each step only while it is open. So a part sent again finds the
/// steps it moved already where it would put them.
/// </summary>
internal sealed class InspectStepContext(GroupExecution execution, InspectWorkflow inspect, Guid? actorId)
{
    public bool HasEnded(string stepKey) => execution.FindStep(stepKey) is { IsEnded: true };

    public void Complete(string stepKey, StepReport report)
    {
        if (execution.FindStep(stepKey) is { IsEnded: true } ended && !Equals(ended.Report, report))
            return;

        execution.CompleteStep(stepKey, report, actorId);
    }

    public void Progress(int recorded, int batches)
    {
        if (execution.FindStep(InspectWorkflow.StepKeys.Record) is not { IsEnded: false } step)
            return;

        var held = (step.Report as RecordInterfaceReport)?.Recorded ?? 0;
        execution.ReportStepProgress(
            InspectWorkflow.StepKeys.Record, new RecordInterfaceReport(Math.Max(held, recorded), batches), actorId);
    }

    public void Pass(string stepKey, string reason)
    {
        if (!HasEnded(stepKey))
            execution.MarkStepInactive(stepKey, reason, actorId);
    }

    public void EndImport(ImportInterfaceReport report)
    {
        if (inspect.Import is not null && !HasEnded(InspectWorkflow.StepKeys.Import))
            execution.CompleteStep(InspectWorkflow.StepKeys.Import, report, actorId);
    }

    /// <summary>
    /// Ends the steps that were not reached, and says why. The steps become inactive, and an import that was asked for
    /// ends with nothing imported.
    /// </summary>
    /// <param name="importWhy">Why nothing was imported, as the end of "Nothing was imported: …".</param>
    public void EndUnread(string reason, string importWhy)
    {
        Pass(InspectWorkflow.StepKeys.Fetch, reason);
        Pass(InspectWorkflow.StepKeys.Read, reason);
        Pass(InspectWorkflow.StepKeys.Record, reason);
        EndImport(new ImportInterfaceReport(false, $"Nothing was imported: {importWhy}."));
    }
}

/// <summary>
/// Asks for a draft level's inputs, outputs or both to be brought in line with what its module declares (ADR018).
/// Like a source check, it is answered later. An inspect reads the module that the level names, and the reading's last
/// batch imports it. Rows are added, changed and removed to match. Who provides each place is kept where the row still
/// has that place.
/// </summary>
/// <param name="Level">An <c>EnvironmentLevel</c>: <c>Foundation</c> or <c>Slot</c>.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsWrite)]
public sealed record ImportBlueprintDraftInterfaceCommand(
    Guid Id,
    Guid VersionId,
    string? Level,
    bool Inputs = false,
    bool Outputs = false) : ICommand<ImportBlueprintDraftInterfaceCommand>;

internal sealed class ImportBlueprintDraftInterfaceCommandHandler(
    IBlueprintRepository repository,
    ISourceInterfaceRepository observations,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ImportBlueprintDraftInterfaceCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ImportBlueprintDraftInterfaceCommand request, CancellationToken cancellationToken)
    {
        var (blueprint, actorId) = await BlueprintDrafts.LoadAsync(
            repository, principal, ownership, request.Id, request.VersionId, cancellationToken);
        var version = blueprint.FindVersion(request.VersionId)!;

        if (version.Status != VersionStatus.Draft)
            throw new OrchestratorDomainException($"Version '{version.VersionTag}' is no longer a draft.");

        var level = BlueprintDrafts.ToLevel(request.Level);
        var source = version.ToolAt(level)?.Source
                     ?? throw new OrchestratorDomainException(
                         "This level names no source yet. Choose its source, and import once it has been found.");

        // Read again rather than from what an earlier reading left: the module behind a branch moves. The inspect the
        // import asks for fetches the level's source itself, so no check of the whole version is asked.
        var observation = await observations.GetAsync(version.Id, level, cancellationToken);
        var isNew = observation is null;
        observation ??= SourceInterface.Observe(blueprint.Id, version.Id, level, actorId);
        observation.RequestImport(source, request.Inputs, request.Outputs, actorId);

        if (isNew)
            observations.Add(observation);
        else
            observations.Update(observation);

        return blueprint.Id;
    }
}

/// <summary>
/// Applies the import an inspect carries, once its reading has finished. When the reading is of the source the import
/// was asked for, it applies the import to the draft. When it is not, it reports why nothing was imported.
/// </summary>
internal static class InspectImports
{
    /// <param name="reportedTypes">
    /// The type each output was last reported with by an earlier version's instance, by output name.
    /// </param>
    public static ImportInterfaceReport Apply(
        Blueprint blueprint, SourceInterface observation, InspectImport import, IReadOnlyDictionary<string, string>? reportedTypes = null)
    {
        if (observation.State == SourceInterfaceState.Unreadable)
            return new ImportInterfaceReport(false, $"Nothing was imported: {observation.Message}");

        if (import.ForSource != observation.ReadFrom)
        {
            return new ImportInterfaceReport(
                false, "Nothing was imported: the source changed while the module was being read. Import again.");
        }

        try
        {
            var result = SourceInterfaceImport.Apply(
                blueprint, observation.BlueprintVersionId, observation, import.Inputs, import.Outputs, import.RequestedById,
                reportedTypes);

            return new ImportInterfaceReport(true, result.Describe());
        }
        catch (OrchestratorDomainException refused)
        {
            // The draft's own rules said no — an input another one still names, a version published meanwhile.
            return new ImportInterfaceReport(false, $"Nothing was imported: {refused.Message}");
        }
    }
}

/// <summary>
/// The type each output of a blueprint's level was last reported with, by the instances that its published versions
/// built. An output block never declares this type, so it is offered to a draft's import (ADR018). What an apply found
/// never changes a published version. Only a draft takes it, through its import.
/// </summary>
internal static class ReportedOutputTypes
{
    public static async ValueTask<IReadOnlyDictionary<string, string>> ForAsync(
        Blueprint blueprint,
        EnvironmentLevel? level,
        IWorkloadInstanceReader workloadInstances,
        IEnvironmentInstanceReader environmentInstances,
        CancellationToken ct)
    {
        List<EntityRef> versions =
        [
            .. blueprint.Versions.Where(version => version.Status != VersionStatus.Draft)
                .Select(version => EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id))
        ];

        if (versions.Count == 0)
            return new Dictionary<string, string>();

        IEnumerable<Instance> built = level switch
        {
            null => await workloadInstances.GetObservedAtAsync(versions, ct),
            EnvironmentLevel.Foundation => (await environmentInstances.GetObservedAtAsync(versions, ct)).OfType<FoundationInstance>(),
            _ => (await environmentInstances.GetObservedAtAsync(versions, ct)).OfType<SlotInstance>()
        };

        // The latest report of each output wins: a later version may have changed what it returns.
        var latest = new Dictionary<string, (string Type, DateTimeOffset At)>(StringComparer.Ordinal);

        foreach (var deployment in built.SelectMany(instance => instance.Deployments)
                     .Where(deployment => deployment.OutputTypes is not null && versions.Contains(deployment.BlueprintVersionRef)))
        {
            foreach (var (name, type) in deployment.OutputTypes!)
            {
                if (!latest.TryGetValue(name, out var kept) || kept.At < deployment.DeployedAt)
                    latest[name] = (type, deployment.DeployedAt);
            }
        }

        return latest.ToDictionary(output => output.Key, output => output.Value.Type, StringComparer.Ordinal);
    }
}

// ── Reading it ──

/// <summary>The status of reading one level of a draft's module, and of an import from it.</summary>
/// <param name="State">
/// A <c>SourceInterfaceState</c>: <c>Unread</c>, <c>Reading</c>, <c>Read</c> or <c>Unreadable</c>.
/// </param>
/// <param name="ReadPending">Whether a reading was asked for that no inspect has finished.</param>
/// <param name="ImportPending">Whether an import waits on a reading still to come.</param>
/// <param name="LastImportMessage">
/// What the last import did, or why it did nothing. It is the report of the import step of its inspect.
/// </param>
public sealed record SourceInterfaceDto(
    Guid Id,
    string? Level,
    string State,
    string? ReadFrom,
    string? Digest,
    string? Message,
    bool ReadPending,
    bool ImportPending,
    bool ImportsInputs,
    bool ImportsOutputs,
    string? LastImportMessage,
    bool LastImportSucceeded,
    DateTimeOffset? LastImportAt);

/// <summary>The status of reading one level of a draft's module. Null when a reading was never asked for.</summary>
/// <param name="Level">An <c>EnvironmentLevel</c>: <c>Foundation</c> or <c>Slot</c>.</param>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetSourceInterfaceQuery(Guid VersionId, string? Level = null)
    : IQuery<GetSourceInterfaceQuery, SourceInterfaceDto?>;

internal sealed class GetSourceInterfaceQueryHandler(
    ISourceInterfaceReader observations,
    IWorkflowReader workflows,
    IGroupExecutionReader executions) : IRequestHandler<GetSourceInterfaceQuery, ValueTask<SourceInterfaceDto?>>
{
    public async ValueTask<SourceInterfaceDto?> Handle(GetSourceInterfaceQuery request, CancellationToken cancellationToken)
    {
        var level = BlueprintDrafts.ToLevel(request.Level);

        if (await observations.GetAsync(request.VersionId, level, cancellationToken) is not { } observed)
            return null;

        // The last inspect that carried an import, not the latest one: a check's reading after it carries none of its own.
        var (message, imported, at) = await LastImportAsync(observed, cancellationToken);

        return new SourceInterfaceDto(
            observed.Id,
            level.ToString(),
            observed.State.ToString(),
            observed.ReadFrom,
            observed.Digest,
            observed.Message,
            observed.ReadRequestedAt is not null,
            observed.IsImportPending,
            observed.ImportsInputs,
            observed.ImportsOutputs,
            message,
            imported,
            at);
    }

    /// <summary>
    /// What the last import did, however its step ended. It is the step's report, or why nothing was imported when the
    /// step failed or was passed over: a version that was discarded or published, or retries that ran out. Nothing
    /// while the step has not ended.
    /// </summary>
    private async ValueTask<(string? Message, bool Imported, DateTimeOffset? At)> LastImportAsync(
        SourceInterface observed,
        CancellationToken ct)
    {
        if (await workflows.GetLatestImportAsync(observed.ToRef(), ct) is not { LatestAttempt: { } attempt } inspect)
            return (null, false, null);

        var step = (await executions.ListForAttemptAsync(inspect.Id, attempt.Sequence, ct))
            .SelectMany(execution => execution.Steps)
            .FirstOrDefault(each => each.StepKey == InspectWorkflow.StepKeys.Import);

        return step switch
        {
            { Status: StepStatus.Succeeded, Report: ImportInterfaceReport report } => (report.Message, report.Imported, step.CompletedAt),
            { Status: StepStatus.Failed } => ($"Nothing was imported. {step.Error}", false, step.CompletedAt),
            { Status: StepStatus.Inactive or StepStatus.Skipped } => ($"Nothing was imported. {step.Reason}", false, step.CompletedAt),
            _ => (null, false, null)
        };
    }
}

// ── How a level stands to its tool ──

/// <summary>How one input or output of a level compares with what its tool declares.</summary>
public enum ToolComparison
{
    /// <summary>The tool declares it as the level takes it.</summary>
    Same = 1,

    /// <summary>
    /// The tool declares it, and its type, required flag, default, description or sensitivity differ.
    /// </summary>
    Differs = 2,

    /// <summary>The level takes it, and the tool does not declare it.</summary>
    NotInTool = 3,

    /// <summary>The tool declares it, and the level does not take it.</summary>
    NotTaken = 4
}

/// <param name="Comparison">A <see cref="ToolComparison"/>.</param>
/// <param name="Aspects">
/// Where it differs, as an import names it: <c>type</c>, <c>required</c>, <c>default</c>, <c>description</c>.
/// </param>
/// <param name="Declared">What the tool declares. Null when the tool declares nothing of that name.</param>
public sealed record ToolInputComparisonModel(string Name, string Comparison, IReadOnlyList<string> Aspects, ObservedInputDto? Declared);

/// <param name="Comparison">A <see cref="ToolComparison"/>.</param>
/// <param name="Aspects">
/// Where it differs, as an import names it: <c>type</c>, <c>sensitive</c>, <c>description</c>.
/// </param>
/// <param name="Declared">What the tool declares. Null when the tool declares nothing of that name.</param>
public sealed record ToolOutputComparisonModel(string Name, string Comparison, IReadOnlyList<string> Aspects, ObservedOutputDto? Declared);

/// <summary>
/// How a level's inputs and outputs compare with what the last reading found that its tool declares (ADR018).
/// </summary>
/// <param name="OfSource">
/// Whether the reading is of the source the level names now. A reading of a source that has since changed, a reading
/// still under way, or one that failed compares nothing.
/// </param>
/// <param name="Inputs">
/// Every input the level takes or the tool declares. Empty when <paramref name="OfSource"/> is false.
/// </param>
/// <param name="Outputs">
/// Every output the level takes from the tool or the tool declares. It leaves out outputs read after the apply or
/// declared by each environment, because the platform supplies those. Empty when the tool publishes no outputs of its
/// own.
/// </param>
public sealed record ToolComparisonModel(
    bool OfSource,
    IReadOnlyList<ToolInputComparisonModel> Inputs,
    IReadOnlyList<ToolOutputComparisonModel> Outputs);

/// <summary>
/// How one level of a version compares with what its tool declares, by the differences an import works from. It gives
/// what the table shows on each row, and what a row's sheet leaves to the tool.
/// </summary>
[RequiresPermission(PermissionNames.InfrastructureBlueprintsRead)]
public sealed record GetToolComparisonQuery(Guid SourceInterfaceId) : IQuery<GetToolComparisonQuery, ToolComparisonModel>;

internal sealed class GetToolComparisonQueryHandler(ISourceInterfaceReader observations, IBlueprintReader blueprints)
    : IRequestHandler<GetToolComparisonQuery, ValueTask<ToolComparisonModel>>
{
    private static readonly ToolComparisonModel Nothing = new(false, [], []);

    public async ValueTask<ToolComparisonModel> Handle(GetToolComparisonQuery request, CancellationToken cancellationToken)
    {
        if (await observations.GetByIdAsync(request.SourceInterfaceId, cancellationToken) is not { } observed
            || await blueprints.GetVersionByIdAsync(observed.BlueprintVersionId, cancellationToken) is not { } version
            || !observed.Describes(version.ToolAt(observed.Level)?.Source))
        {
            return Nothing;
        }

        var inputs = SourceInterfaceImport.InputDifferences(version, observed).ToDictionary(change => change.Name, StringComparer.Ordinal);
        var outputs = SourceInterfaceImport.OutputDifferences(version, observed).ToDictionary(change => change.Name, StringComparer.Ordinal);
        var ownOutputs = version.OutputsAt(observed.Level).Where(output => output.Source is OwnOutput)
            .Select(output => output.Name).ToHashSet(StringComparer.Ordinal);

        return new ToolComparisonModel(
            true,
            [
                .. observed.Inputs.OrderBy(input => input.Order).Select(input => new ToolInputComparisonModel(
                    input.Name,
                    Of(inputs.GetValueOrDefault(input.Name)?.Change),
                    inputs.GetValueOrDefault(input.Name)?.Aspects ?? [],
                    new ObservedInputDto(input.Name, input.Order, input.TypeSchema, input.Required, input.Description, input.DefaultJson))),
                .. inputs.Values.Where(change => change.Change == InterfaceChange.Removed)
                    .Select(change => new ToolInputComparisonModel(change.Name, nameof(ToolComparison.NotInTool), [], null))
            ],
            observed.PublishesOutputs
                ?
                [
                    .. observed.Outputs.OrderBy(output => output.Order)
                        .Where(output => ownOutputs.Contains(output.Name) || outputs.ContainsKey(output.Name))
                        .Select(output => new ToolOutputComparisonModel(
                            output.Name,
                            Of(outputs.GetValueOrDefault(output.Name)?.Change),
                            outputs.GetValueOrDefault(output.Name)?.Aspects ?? [],
                            new ObservedOutputDto(output.Name, output.Order, output.TypeSchema, output.Description, output.Sensitive))),
                    .. outputs.Values.Where(change => change.Change == InterfaceChange.Removed)
                        .Select(change => new ToolOutputComparisonModel(change.Name, nameof(ToolComparison.NotInTool), [], null))
                ]
                : []);
    }

    /// <summary>
    /// What a declared row's difference says about it. No difference means the same. An added row is one the level does
    /// not take, which an import would add.
    /// </summary>
    private static string Of(InterfaceChange? change) => change switch
    {
        InterfaceChange.Changed => nameof(ToolComparison.Differs),
        InterfaceChange.Added => nameof(ToolComparison.NotTaken),
        _ => nameof(ToolComparison.Same)
    };
}
