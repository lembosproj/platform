using System.Text.Json;
using System.Text.Json.Nodes;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>How one input of an instance's module stands now against the value it was applied with.</summary>
public enum InputChange
{
    /// <summary>The same value both times.</summary>
    Same = 1,

    /// <summary>Another value now.</summary>
    Changed = 2,

    /// <summary>Not among the values applied, and among them now.</summary>
    Added = 3,

    /// <summary>Among the values applied, and not among them now.</summary>
    Removed = 4
}

/// <summary>One input of an instance's module, as applied and as it would be applied now.</summary>
/// <param name="Applied">The value it was applied with, as JSON. Null where it was not applied.</param>
/// <param name="Now">The value it would be applied with now, as JSON. Null where it is no longer given.</param>
/// <param name="Definition">
/// The input as the version that stands declares it. Where only the version it is asked to run declares it, it is the
/// input as that version declares it. It gives the type, so each value is read as its tool takes it. Null for a value
/// that neither version declares.
/// </param>
public sealed record InstanceInputDto(
    string Name,
    string? Applied,
    string? Now,
    InputChange Change,
    InputDefinitionDto? Definition = null);

/// <summary>
/// What the latest drift check found at an instance, while it still describes what stands. Once a later deployment
/// replaces what it checked, the finding no longer applies.
/// </summary>
/// <param name="WorkflowId">The drift check, to open in its subject's Activity.</param>
/// <param name="Attempt">The attempt of the drift check that found it.</param>
/// <param name="Count">How many resources it found changed or gone outside Lembos.</param>
/// <param name="Report">
/// What it read: each resource changed or gone, and each still as the tool left it. Null where the check's record is
/// gone.
/// </param>
public sealed record InstanceDriftCheckDto(
    Guid WorkflowId,
    int Attempt,
    DateTimeOffset CheckedAt,
    int Count,
    bool FoundDrift,
    DriftReportDto? Report);

/// <summary>
/// Whether an instance stands as it is asked to: its versions, the values its module was applied with, and what stands
/// there.
/// </summary>
/// <param name="HasDrifted">
/// The latest drift check found what stands changed outside Lembos. Only a live instance drifts.
/// </param>
/// <param name="IsOutOfDate">
/// A deploy would change it. Either its versions are not those it is asked to run, because a release is under way or
/// did not finish. Or the values it would be applied with now are not those it was applied with, because a
/// dependency's outputs or an environment's values have changed (ADR005). This is not drift: nothing changed outside
/// Lembos, and what stands is what Lembos applied.
/// </param>
/// <param name="VersionsDiffer">What runs is not the blueprint version or the artifact it is asked to run.</param>
/// <param name="InputsKnown">
/// Whether the inputs could be compared: the deployment that stands recorded what it was applied with, and what it
/// would be applied with now could be worked out.
/// </param>
/// <param name="InputsUnknownBecause">Why the inputs could not be compared, written for the person reading.</param>
/// <param name="InputsDiffer">At least one input is not the same now.</param>
/// <param name="Inputs">
/// Every input that its versions declare, in their order, then any other value on either side, by name. An input given
/// on neither side had its default applied both times, so it is the same.
/// </param>
/// <param name="Unresolved">
/// References that name something that is not there now, such as a dependency that is no longer built. Their inputs
/// are left out of the values now.
/// </param>
/// <param name="LatestCheck">What the latest drift check found. Null where no drift check has read what stands.</param>
/// <param name="CanBeChecked">
/// Whether a drift check can be asked for here: something stands, built by a tool that is checked.
/// </param>
/// <param name="CannotBeCheckedBecause">Why not, written for the person reading. Null where it can.</param>
/// <param name="Deployed">
/// What the deployment that stands set, as its work reported it. Null where nothing stands.
/// </param>
/// <param name="Outputs">
/// What the deployment that stands published, as the run in <paramref name="Deployed"/> recorded it. Null for a
/// deployment that an earlier version of the platform recorded.
/// </param>
public sealed record InstanceDriftDto(
    bool HasDrifted,
    bool IsOutOfDate,
    bool VersionsDiffer,
    bool InputsKnown,
    string? InputsUnknownBecause,
    bool InputsDiffer,
    IReadOnlyList<InstanceInputDto> Inputs,
    IReadOnlyList<string> Unresolved,
    InstanceDriftCheckDto? LatestCheck = null,
    bool CanBeChecked = false,
    string? CannotBeCheckedBecause = null,
    InstanceDeployedDto? Deployed = null,
    InstanceOutputsDto? Outputs = null);

/// <summary>
/// What the deployment that stands published, output by output, as the version it was made from declares them
/// (ADR005). Each output has the value its run recorded and the type its tool reported with it. A sensitive output's
/// value is never sent. Only a run records a value, and nobody writes one by hand, so what a consumer reads is what
/// stands.
/// </summary>
/// <param name="NoneBecause">
/// Why no output has a value to show, written for the person reading. Null where one has.
/// </param>
/// <param name="Outputs">Each output the standing version declares, in its order; empty where nothing stands.</param>
public sealed record InstanceOutputsDto(string? NoneBecause, IReadOnlyList<InstanceOutputDto> Outputs);

/// <summary>One output of the version that stands, and what its run recorded for it.</summary>
/// <param name="Definition">
/// The output as the version declares it: its type, where it is read from, and its description.
/// </param>
/// <param name="Recorded">Whether the run recorded a value for it. A recorded null is a value.</param>
/// <param name="Json">
/// The recorded value as JSON. Null where no value was recorded. Always null for a sensitive output, whose value never
/// leaves the platform.
/// </param>
/// <param name="Sensitive">Whether its value is kept out of sight: the version says so, or its tool marked it.</param>
/// <param name="ReportedTypeSchema">
/// The type its tool reported with the value, as JSON Schema. This matters for a module's output, whose block declares
/// no type. Null where the tool reported no type.
/// </param>
public sealed record InstanceOutputDto(
    OutputDefinitionDto Definition,
    bool Recorded,
    string? Json,
    bool Sensitive,
    string? ReportedTypeSchema);

/// <summary>
/// The deployment that stands: when it was made and by which workflow, what its work recorded standing, and what the
/// latest deployment here that changed anything set. This is what stands as Lembos last left it, before any drift check
/// has read it.
/// </summary>
/// <param name="LastChanged">
/// The latest kept deployment whose work changed something, with what it changed. This is the standing one, or an
/// earlier one where the deployments after it found that what stood was already as asked. Null where the work of none
/// of the kept deployments recorded a change.
/// </param>
/// <param name="Standing">
/// What the standing deployment's work recorded standing once it ended: each resource of the module's state, or each
/// object of the chart's release. They are sorted by address, with what each holds and what that deployment did to it.
/// Null where its work ran before Lembos kept what stands, or where its work could not read what stands.
/// </param>
/// <param name="StandingOmitted">How many more stand than <paramref name="Standing"/> names.</param>
public sealed record InstanceDeployedDto(
    Guid WorkflowId,
    int Attempt,
    DateTimeOffset DeployedAt,
    InstanceDeploymentChangesDto? LastChanged,
    IReadOnlyList<StandingResourceDto>? Standing = null,
    int StandingOmitted = 0);

/// <summary>
/// One resource or object a deployment left standing, as its tool recorded it, and what that deployment did to it.
/// </summary>
/// <param name="Address">A Terraform resource's address, or a chart's object as <c>namespace/Kind/name</c>.</param>
/// <param name="Values">What it holds, as one JSON object. Null where it was too long to keep.</param>
/// <param name="Sensitive">
/// The attributes the tool marks sensitive, or a Secret's value paths. Their values are not in
/// <paramref name="Values"/>.
/// </param>
/// <param name="Action">What the deployment's apply or upgrade did to it. Null where it left it as it was.</param>
public sealed record StandingResourceDto(
    string Address,
    string? Values,
    IReadOnlyList<string> Sensitive,
    KubernetesObjectDto? Kubernetes,
    ChangeAction? Action);

/// <summary>
/// One deployment here, and what its work did to each resource or object, as its apply or its upgrade reported.
/// </summary>
/// <param name="Omitted">How many more it changed than <paramref name="Changes"/> names.</param>
public sealed record InstanceDeploymentChangesDto(
    Guid WorkflowId,
    int Attempt,
    DateTimeOffset DeployedAt,
    IReadOnlyList<AppliedChangeDto> Changes,
    int Omitted);

/// <summary>
/// Whether a component's or a resource's instance has drifted, as the latest drift check found what stands there. And
/// whether it is out of date: its versions, and its inputs compared with the values its standing deployment was applied
/// with. The inputs are worked out now, as a new deploy would work them out (ADR005).
/// </summary>
/// <remarks>
/// <b>Worked out when it is read.</b> A dependency's outputs, an environment's values or a spec's references change
/// without a new version of this instance. So the values now are known only by working them out, and a list of many
/// instances cannot afford that. A list's <c>isOutOfDate</c> compares the versions alone.
/// </remarks>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetWorkloadInstanceDriftQuery(Guid InstanceId) : IQuery<GetWorkloadInstanceDriftQuery, InstanceDriftDto?>;

internal sealed class GetWorkloadInstanceDriftQueryHandler(
    IWorkloadInstanceReader instances,
    IGroupExecutionReader executions,
    InstanceInputResolver inputs,
    IBlueprintReader blueprints) : IRequestHandler<GetWorkloadInstanceDriftQuery, ValueTask<InstanceDriftDto?>>
{
    public async ValueTask<InstanceDriftDto?> Handle(GetWorkloadInstanceDriftQuery request, CancellationToken cancellationToken)
    {
        if (await instances.GetAsync(request.InstanceId, cancellationToken) is not { } instance)
            return null;

        var live = instance.Lifecycle == InstanceLifecycle.Live;
        var versionsDiffer = instance.VersionsDiffer;
        var check = await LatestCheckAsync(instance, cancellationToken);
        var standsDrifted = live && check is { FoundDrift: true };
        var because = DriftCheckWorkflow.RefusalAt(instance);
        var deployed = await DeployedAsync(instance, cancellationToken);
        var standingVersion = instance.Deployment is { } stands
            ? await blueprints.GetVersionByIdAsync(stands.BlueprintVersionRef.Id, cancellationToken)
            : null;
        var outputs = Outputs(instance, standingVersion);

        InstanceDriftDto Unknown(string inputsUnknownBecause) =>
            new(standsDrifted, versionsDiffer, versionsDiffer, false, inputsUnknownBecause, false, [], [], check,
                because is null, because, deployed, outputs);

        if (instance.Deployment is not { } standing)
            return Unknown("Nothing stands here yet, so nothing was applied.");

        if (standing.InputsJson is not { } applied)
            return Unknown("What stands was deployed before Lembos kept the values it was applied with.");

        InstanceInputsModel now;

        try
        {
            now = await inputs.ForAsync(InstanceFacts.OfStanding(instance, standing), cancellationToken);
        }
        catch (Exception refused) when (refused is OrchestratorDomainException or NotFoundException)
        {
            return Unknown($"What it would be applied with now cannot be worked out: {refused.Message}");
        }

        var declared = await DeclaredInputsAsync(instance, standingVersion, cancellationToken);
        var compared = InstanceInputDiff.Between(applied, now.ValuesJson, declared);
        var inputsDiffer = compared.Any(input => input.Change != InputChange.Same);

        // Versions or inputs that differ are not drift: nothing changed outside Lembos, and a deploy applies them.
        return new InstanceDriftDto(
            standsDrifted, versionsDiffer || inputsDiffer, versionsDiffer, true, null, inputsDiffer, compared,
            now.Unresolved, check, because is null, because, deployed, outputs);
    }

    /// <summary>
    /// The inputs that the version that stands declares, then those that only the version it is asked to run declares.
    /// What a new version adds is given now, and was not applied.
    /// </summary>
    private async ValueTask<IReadOnlyList<InputDefinition>> DeclaredInputsAsync(
        WorkloadInstance instance,
        BlueprintVersion? standingVersion,
        CancellationToken ct)
    {
        var stands = standingVersion?.InputsAt(level: null) ?? [];

        if (instance.Desired.BlueprintVersionRef.Id == standingVersion?.Id)
            return stands;

        var asked = (await blueprints.GetVersionByIdAsync(instance.Desired.BlueprintVersionRef.Id, ct))?.InputsAt(level: null) ?? [];

        return [.. stands, .. asked.Where(input => stands.All(known => known.Name != input.Name))];
    }

    /// <summary>
    /// Each output that the standing deployment's version declares, with what its run recorded. A sensitive value is
    /// left out here, so it never reaches a page.
    /// </summary>
    private static InstanceOutputsDto Outputs(WorkloadInstance instance, BlueprintVersion? standingVersion)
    {
        if (instance.Deployment is not { } standing)
        {
            return new InstanceOutputsDto(
                instance.Lifecycle == InstanceLifecycle.TornDown
                    ? "Nothing stands here any more, so nothing is published."
                    : "Nothing stands here yet. Its outputs are recorded when a run applies it.",
                []);
        }

        var declared = standingVersion?.ToolAt(level: null)?.Outputs ?? [];
        var recorded = ValuesOf(standing.Outputs);
        var marked = standing.SensitiveOutputNames ?? [];

        List<InstanceOutputDto> outputs =
        [
            .. declared.Select(output =>
            {
                var found = recorded.TryGetValue(output.Name, out var value);
                var sensitive = output.Sensitive || marked.Contains(output.Name, StringComparer.Ordinal);

                return new InstanceOutputDto(
                    ContractProjection.Output(output), found, found && !sensitive ? value : null, sensitive,
                    standing.OutputTypes?.GetValueOrDefault(output.Name));
            })
        ];

        var none = declared.Count == 0
            ? "The version it stands at declares no outputs."
            : outputs.Any(output => output.Recorded)
                ? null
                : "The run that deployed it recorded no outputs.";

        return new InstanceOutputsDto(none, outputs);
    }

    /// <summary>What a deployment published, by name, each value as JSON. Empty where it published nothing.</summary>
    private static Dictionary<string, string?> ValuesOf(string? outputs)
    {
        if (string.IsNullOrWhiteSpace(outputs))
            return [];

        try
        {
            return JsonNode.Parse(outputs) is JsonObject values
                ? values.ToDictionary(value => value.Key, string? (value) => value.Value?.ToJsonString() ?? "null", StringComparer.Ordinal)
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The deployment that stands, and what the latest deployment here that changed anything set. The changes come from
    /// its work's apply or upgrade step, found by walking back from the standing one. Null where nothing stands.
    /// </summary>
    private async ValueTask<InstanceDeployedDto?> DeployedAsync(WorkloadInstance instance, CancellationToken ct)
    {
        if (instance.Deployment is not { } standing)
            return null;

        var standingWork = await executions.GetAsync(standing.MadeBy.Id, ct);
        InstanceDeploymentChangesDto? lastChanged = null;

        foreach (var deployment in instance.Deployments.Reverse().SkipWhile(each => each != standing))
        {
            var made = deployment == standing ? standingWork : await executions.GetAsync(deployment.MadeBy.Id, ct);
            var (changes, omitted) = ChangesOf(made);

            if (made is null || (changes ?? []).Count + omitted == 0)
                continue;

            lastChanged = new InstanceDeploymentChangesDto(
                made.WorkflowId, made.Attempt, deployment.DeployedAt, AppliedChangeDto.From(changes) ?? [], omitted);
            break;
        }

        var (held, heldOmitted) = standingWork?.Steps.Select(step => step.Report)
                .FirstOrDefault(report => report is ReadOutputsReport or ReadStatusReport) switch
        {
            ReadOutputsReport outputs => (outputs.Standing, outputs.StandingOmitted),
            ReadStatusReport status => (status.Standing, status.StandingOmitted),
            _ => (null, 0)
        };

        // What the standing deployment did to each, by address: a plan and a state name a resource alike, and a diff and
        // a manifest name an object alike.
        var done = (ChangesOf(standingWork).Changes ?? [])
            .GroupBy(change => change.Address, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Action, StringComparer.Ordinal);

        return new InstanceDeployedDto(
            standingWork?.WorkflowId ?? Guid.Empty,
            standingWork?.Attempt ?? 1,
            standing.DeployedAt,
            lastChanged,
            held?
                .Select(resource => new StandingResourceDto(
                    resource.Address,
                    resource.Values,
                    resource.Sensitive ?? [],
                    KubernetesObjectDto.From(resource.Kubernetes),
                    done.TryGetValue(resource.Address, out var action) ? action : null))
                .ToList(),
            heldOmitted);
    }

    /// <summary>
    /// What a deployment's work changed, as its apply or its upgrade step reported. None where it changed nothing.
    /// </summary>
    private static (IReadOnlyList<AppliedChange>? Changes, int Omitted) ChangesOf(GroupExecution? made) =>
        made?.Steps.Select(step => step.Report).FirstOrDefault(report => report is ApplyReport or UpgradeReport) switch
        {
            ApplyReport apply => (apply.Changes, apply.Omitted),
            UpgradeReport upgrade => (upgrade.Changes, upgrade.Omitted),
            _ => (null, 0)
        };

    /// <summary>The latest drift check's finding while it describes what stands, with what its report named.</summary>
    private async ValueTask<InstanceDriftCheckDto?> LatestCheckAsync(WorkloadInstance instance, CancellationToken ct)
    {
        if (instance.CurrentDrift is not { } finding)
            return null;

        var found = await executions.GetAsync(finding.MadeBy.Id, ct);
        var report = found?.Steps.Select(step => step.Report).OfType<DriftReport>().FirstOrDefault();

        return new InstanceDriftCheckDto(
            found?.WorkflowId ?? Guid.Empty,
            found?.Attempt ?? 1,
            finding.CheckedAt,
            finding.Count,
            finding.FoundDrift,
            report is null ? null : DriftReportDto.From(report));
    }
}

/// <summary>The one comparison of two sets of a module's inputs, each one JSON object by input name.</summary>
internal static class InstanceInputDiff
{
    /// <summary>
    /// Every input that <paramref name="declared"/> names, in its order, then any other input on either side, by name.
    /// Each comes with how it changed. An input given on neither side had its default applied both times, so it is the
    /// same. Values are compared as JSON, so the same value written with different spacing or key order is the same.
    /// </summary>
    public static IReadOnlyList<InstanceInputDto> Between(
        string appliedJson,
        string nowJson,
        IReadOnlyList<InputDefinition>? declared = null)
    {
        var applied = Read(appliedJson);
        var now = Read(nowJson);
        var definitions = (declared ?? []).DistinctBy(input => input.Name).ToList();
        var undeclared = applied.Keys.Union(now.Keys)
            .Where(name => definitions.All(input => input.Name != name))
            .Order(StringComparer.Ordinal);

        return
        [
            .. definitions.Select(input => input.Name).Concat(undeclared).Select(name =>
            {
                var before = applied.GetValueOrDefault(name);
                var after = now.GetValueOrDefault(name);
                var change = (applied.ContainsKey(name), now.ContainsKey(name)) switch
                {
                    (false, true) => InputChange.Added,
                    (true, false) => InputChange.Removed,
                    _ => JsonNode.DeepEquals(before, after) ? InputChange.Same : InputChange.Changed
                };

                return new InstanceInputDto(
                    name,
                    applied.ContainsKey(name) ? Text(before) : null,
                    now.ContainsKey(name) ? Text(after) : null,
                    change,
                    definitions.FirstOrDefault(input => input.Name == name) is { } definition
                        ? ContractProjection.Input(definition)
                        : null);
            })
        ];
    }

    private static Dictionary<string, JsonNode?> Read(string json) =>
        JsonNode.Parse(json) is JsonObject values
            ? values.ToDictionary(value => value.Key, value => value.Value?.DeepClone(), StringComparer.Ordinal)
            : new Dictionary<string, JsonNode?>(StringComparer.Ordinal);

    private static string Text(JsonNode? value) => value?.ToJsonString(Compact) ?? "null";

    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };
}
