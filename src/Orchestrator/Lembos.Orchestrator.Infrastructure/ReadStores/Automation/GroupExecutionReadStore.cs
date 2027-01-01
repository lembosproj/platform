using System.Text.Json;
using GreenDonut.Data;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Persistence.Configurations.Automation;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Automation;

internal sealed class GroupExecutionReadStore(OrchestratorDbContext context) : IGroupExecutionReadStore
{
    public async Task<IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>> GetSummariesAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, GroupExecutionSummaryDto>();

        var executions = await Executions().Where(execution => ids.Contains(execution.Id)).ToListAsync(ct);

        return (await SummariesAsync(executions, ct)).ToDictionary(summary => summary.Id);
    }

    public async Task<IReadOnlyDictionary<Guid, GroupExecutionSummaryDto>> GetLatestAtAsync(
        IReadOnlyList<Guid> instanceIds,
        CancellationToken ct = default)
    {
        if (instanceIds.Count == 0)
            return new Dictionary<Guid, GroupExecutionSummaryDto>();

        // One lookup per instance, so a long history costs no more than a short one.
        var latest = context.Instances
            .Where(instance => instanceIds.Contains(instance.Id))
            .Select(instance => context.GroupExecutions
                .Where(execution => execution.InstanceId == instance.Id && !NotWorkAtTheInstance.Contains(execution.GroupType))
                .OrderByDescending(execution => execution.CreatedAt)
                .ThenByDescending(execution => execution.Id)
                .Select(execution => (Guid?)execution.Id)
                .FirstOrDefault());

        var executions = await Executions().Where(execution => latest.Contains(execution.Id)).ToListAsync(ct);

        return (await SummariesAsync(executions, ct)).ToDictionary(summary => summary.InstanceId!.Value);
    }

    public async Task<IReadOnlyList<GroupExecutionSummaryDto>> ListFailingAsync(
        IReadOnlyList<Guid> ownerIds,
        int take,
        CancellationToken ct = default)
    {
        // The last work to end at each instance: a failure followed by a success there is history, not a problem.
        var lastEnded = context.Instances
            .Where(instance => ownerIds.Contains(instance.OwnerId) && instance.Lifecycle != InstanceLifecycle.TornDown)
            .Select(instance => context.GroupExecutions
                .Where(execution => execution.InstanceId == instance.Id
                                    && execution.EndedAt != null
                                    && !NotWorkAtTheInstance.Contains(execution.GroupType))
                .OrderByDescending(execution => execution.EndedAt)
                .ThenByDescending(execution => execution.Id)
                .Select(execution => (Guid?)execution.Id)
                .FirstOrDefault());

        var ended = await Executions()
            .Where(execution => lastEnded.Contains(execution.Id))
            .OrderByDescending(execution => execution.EndedAt)
            .ToListAsync(ct);

        return [.. (await SummariesAsync(ended, ct)).Where(summary => summary.Status == StepStatus.Failed).Take(take)];
    }

    public async Task<Page<GroupExecutionSummaryDto>> ListCarryingAsync(
        Guid artifactId,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        // Paged in memory: which attempt is a workflow's latest is read across its rows.
        var page = (await CarryingAsync(artifactId, ct)).ToKeysetPage(CarryingKeyOf, CarryingOrder, paging);
        var summaries = (await SummariesAsync(page.Items, ct)).ToDictionary(summary => summary.Id);

        return page.MapItems(paging, execution => summaries.GetValueOrDefault(execution.Id));
    }

    private sealed record CarryingKey(DateTimeOffset At, Guid Id);

    private static CarryingKey CarryingKeyOf(GroupExecution execution) =>
        new(execution.ReachedAt ?? execution.CreatedAt, execution.Id);

    /// <summary>Newest first, and by id where two began at the same moment.</summary>
    private static readonly IComparer<CarryingKey> CarryingOrder = Comparer<CarryingKey>.Create((left, right) =>
        right.At.CompareTo(left.At) is var byTime and not 0 ? byTime : right.Id.CompareTo(left.Id));

    /// <summary>
    /// The latest attempt's group execution of each workflow that deployed <paramref name="artifactId"/>.
    /// </summary>
    private async Task<List<GroupExecution>> CarryingAsync(Guid artifactId, CancellationToken ct)
    {
        var artifact = EntityRef.To(InfrastructureEntityTypes.Artifact, artifactId);
        var carrying = await context.Set<ReleaseStepGroup>().AsNoTracking()
            .Where(group => group.ArtifactRef == artifact)
            .Select(group => new { group.WorkflowId, group.Key })
            .ToListAsync(ct);

        var workflowIds = carrying.Select(group => group.WorkflowId).Distinct().ToList();
        var keys = carrying.Select(group => (group.WorkflowId, group.Key)).ToHashSet();

        var executions = await Executions().Where(execution => workflowIds.Contains(execution.WorkflowId)).ToListAsync(ct);

        // What each workflow's latest attempt did: an earlier attempt's deploy was retried, and the retry is what it did.
        return executions
            .GroupBy(execution => execution.WorkflowId)
            .SelectMany(workflow => workflow.Where(execution => execution.Attempt == workflow.Max(other => other.Attempt)))
            .Where(execution => keys.Contains((execution.WorkflowId, execution.GroupKey)))
            .ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<OutputValueDto>>> GetOutputsMadeByAsync(
        IReadOnlyList<Guid> groupExecutionIds,
        CancellationToken ct = default)
    {
        var at = await context.GroupExecutions.AsNoTracking()
            .Where(execution => groupExecutionIds.Contains(execution.Id) && execution.InstanceId != null)
            .Select(execution => new { execution.Id, InstanceId = execution.InstanceId!.Value })
            .ToListAsync(ct);

        var instanceIds = at.Select(execution => execution.InstanceId).Distinct().ToList();
        var instances = await context.Instances.AsNoTracking()
            .Where(instance => instanceIds.Contains(instance.Id))
            .ToDictionaryAsync(instance => instance.Id, ct);

        var outputs = new Dictionary<Guid, IReadOnlyList<OutputValueDto>>();

        foreach (var execution in at)
        {
            if (instances.GetValueOrDefault(execution.InstanceId)?.FindDeployment(execution.Id) is { } deployment)
            {
                outputs[execution.Id] = OutputsOf(deployment);
            }
        }

        return outputs;
    }

    public async Task<IReadOnlyList<QuietGroupExecutionDto>> ListQuietAsync(
        DateTimeOffset quietSince,
        int take,
        CancellationToken ct = default)
    {
        var quiet = await context.GroupExecutions.AsNoTracking()
            .Where(execution => execution.EndedAt == null
                                && WorkedByTheWorker.Contains(execution.GroupType)
                                && execution.Steps.Any(step => step.Status == StepStatus.Running)
                                && (execution.LastModifiedAt ?? execution.CreatedAt) < quietSince)
            .OrderBy(execution => execution.LastModifiedAt ?? execution.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

        return
        [
            .. quiet.Select(execution => new QuietGroupExecutionDto(
                execution.Id, execution.WorkflowId, execution.Attempt, execution.GroupKey, execution.GroupType,
                execution.CancelRequestedAt is not null, execution.ConcurrencyToken))
        ];
    }

    public async Task<IReadOnlyDictionary<Guid, GroupExecutionWorkflowDto>> GetWorkflowsOfAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, GroupExecutionWorkflowDto>();

        var found = await context.GroupExecutions.AsNoTracking()
            .Where(execution => ids.Contains(execution.Id))
            .Select(execution => new { execution.Id, execution.WorkflowId, execution.Attempt, execution.GroupKey, execution.Subject })
            .ToListAsync(ct);

        return found.ToDictionary(
            execution => execution.Id,
            execution => new GroupExecutionWorkflowDto(
                execution.Id, execution.WorkflowId, execution.Attempt, execution.GroupKey, execution.Subject.Type,
                execution.Subject.Id));
    }

    public async Task<IReadOnlyList<DriftCheckExecutionDto>> ListDriftCheckExecutionsAsync(
        IReadOnlyCollection<Guid>? instanceIds,
        CancellationToken ct = default) =>
        await context.GroupExecutions.AsNoTracking()
            .Where(execution => execution.GroupType == StepGroupType.DriftCheck
                                && execution.InstanceId != null
                                && (instanceIds == null || instanceIds.Contains(execution.InstanceId.Value)))
            .Select(execution => new DriftCheckExecutionDto(
                execution.WorkflowId, execution.Id, execution.InstanceId!.Value, execution.CreatedAt, execution.EndedAt))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<StepExecutionKeyDto>> ListTranscriptsEndedBeforeAsync(
        DateTimeOffset cutoff,
        int take,
        CancellationToken ct = default) =>
        await context.Set<StepExecution>().AsNoTracking()
            .Where(step => step.Transcript != null
                           && step.TranscriptRemovedAt == null
                           && step.CompletedAt != null
                           && step.CompletedAt < cutoff)
            .OrderBy(step => step.CompletedAt)
            .Take(take)
            .Select(step => new StepExecutionKeyDto(
                EF.Property<Guid>(step, StepExecutionConfiguration.GroupExecutionIdColumn), step.StepKey))
            .ToListAsync(ct);

    /// <summary>The groups whose steps the worker runs. The Orchestrator passes the steps of the others.</summary>
    private static readonly StepGroupType[] WorkedByTheWorker =
    [
        StepGroupType.Check, StepGroupType.Inspect, StepGroupType.Provision, StepGroupType.Release,
        StepGroupType.Teardown, StepGroupType.Preview, StepGroupType.DriftCheck
    ];

    /// <summary>
    /// The groups that change nothing at their instance. They are left out before the newest work is picked: picked
    /// first, one of them would hide the work before it.
    /// </summary>
    private static readonly StepGroupType[] NotWorkAtTheInstance = [StepGroupType.Preview, StepGroupType.DriftCheck];

    private IQueryable<GroupExecution> Executions() =>
        context.GroupExecutions.AsNoTracking().Include(execution => execution.Steps);

    /// <summary>
    /// <paramref name="executions"/> as list rows, in the order given, with where they worked and whose they are. A
    /// plan that changes nothing, and a drift check, are left out, because neither is work at the instance.
    /// </summary>
    private async Task<IReadOnlyList<GroupExecutionSummaryDto>> SummariesAsync(
        IReadOnlyList<GroupExecution> executions,
        CancellationToken ct)
    {
        if (executions.Count == 0)
            return [];

        var workflowIds = executions.Select(execution => execution.WorkflowId).Distinct().ToList();
        var workflows = await context.Workflows.AsNoTracking()
            .Include(workflow => workflow.Groups)
            .Where(workflow => workflowIds.Contains(workflow.Id))
            .ToDictionaryAsync(workflow => workflow.Id, ct);

        var subjectIds = executions.Select(execution => execution.Subject.Id).Distinct().ToList();
        var environmentIds = workflows.Values
            .SelectMany(workflow => workflow.Groups.OfType<InstanceStepGroup>())
            .Select(group => group.EnvironmentRef.Id)
            .Concat(subjectIds)
            .Distinct()
            .ToList();

        var names = new Dictionary<Guid, string>();

        foreach (var component in await context.Components.AsNoTracking()
                     .Where(component => subjectIds.Contains(component.Id))
                     .Select(component => new { component.Id, component.Name })
                     .ToListAsync(ct))
        {
            names[component.Id] = component.Name.ToString();
        }

        foreach (var resource in await context.Resources.AsNoTracking()
                     .Where(resource => subjectIds.Contains(resource.Id))
                     .Select(resource => new { resource.Id, resource.Name })
                     .ToListAsync(ct))
        {
            names[resource.Id] = resource.Name.ToString();
        }

        foreach (var environment in await context.Environments.AsNoTracking()
                     .Where(environment => environmentIds.Contains(environment.Id))
                     .Select(environment => new { environment.Id, environment.Name })
                     .ToListAsync(ct))
        {
            names[environment.Id] = environment.Name.ToString();
        }

        List<GroupExecutionSummaryDto> summaries = [];

        foreach (var execution in executions)
        {
            var group = workflows.GetValueOrDefault(execution.WorkflowId)?.FindGroup(execution.GroupKey) as InstanceStepGroup;

            if (group is PreviewStepGroup or DriftCheckStepGroup)
                continue;

            summaries.Add(new GroupExecutionSummaryDto(
                execution.Id, execution.WorkflowId, execution.WorkflowType, execution.Attempt, execution.GroupKey,
                execution.Subject.Type, execution.Subject.Id, names.GetValueOrDefault(execution.Subject.Id),
                execution.InstanceId, group?.EnvironmentRef.Id,
                group is null ? null : names.GetValueOrDefault(group.EnvironmentRef.Id), group?.SlotName, group?.Level,
                execution.Status, execution.ReachedAt, execution.EndedAt,
                execution.Steps.FirstOrDefault(step => step.Status == StepStatus.Failed)?.Error,
                group is not null && execution.FindStep(group.ChangingStep) is { StartedAt: not null }));
        }

        return summaries;
    }

    /// <summary>What a deployment published, without sensitive values, which never leave this way.</summary>
    private static IReadOnlyList<OutputValueDto> OutputsOf(Deployment deployment)
    {
        if (deployment.Outputs is not { Length: > 0 } json)
            return [];

        var sensitive = (deployment.SensitiveOutputNames ?? []).ToHashSet(StringComparer.Ordinal);

        try
        {
            using var document = JsonDocument.Parse(json);

            return document.RootElement.ValueKind != JsonValueKind.Object
                ? []
                :
                [
                    .. document.RootElement.EnumerateObject().Select(output => sensitive.Contains(output.Name)
                        ? new OutputValueDto(output.Name, null, Sensitive: true)
                        : new OutputValueDto(output.Name, output.Value.GetRawText(), Sensitive: false))
                ];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
