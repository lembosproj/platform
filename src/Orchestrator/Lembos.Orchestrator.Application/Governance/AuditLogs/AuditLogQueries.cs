using System.Text.Json;
using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Governance.AuditLogs;

// ── Read models ──

/// <param name="EntityName">
/// What the entity was called when the entry was written, so the log still names it once it is renamed or gone.
/// </param>
/// <param name="Description">
/// The event's own sentence, written with the entry and never recomputed (ADR003). Null on an entry written before
/// descriptions were kept.
/// </param>
/// <param name="Payload">
/// The fields of the domain event that raised the entry, as JSON, so the entry records what changed and not only that
/// something changed.
/// </param>
/// <param name="PayloadType">
/// The event's CLR type name, so the payload can be read back into the concrete event later. This is what makes it
/// possible to rebuild a historical view of an entity at all.
/// </param>
public sealed record AuditLogEntryModel(
    Guid Id,
    Guid EntityId,
    string EntityType,
    string? EntityName,
    string EventName,
    string? Description,
    DateTimeOffset Timestamp,
    ActorDto? Actor,
    string? CorrelationId,
    string? Payload,
    string? PayloadType,
    AuditedWorkflowDto? Workflow = null);

/// <inheritdoc cref="Catalog.BusinessDomains.IBusinessDomainReadStore"/>
public interface IAuditLogReadStore
{
    /// <summary>Every entry for one entity, newest first — the "what happened to this thing" view.</summary>
    Task<IReadOnlyList<AuditLogEntryModel>> GetForEntityAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>
    /// The payloads of the entries named <paramref name="eventName"/> about any of <paramref name="entityIds"/>.
    /// </summary>
    Task<IReadOnlyList<string>> ListPayloadsAsync(
        IReadOnlyCollection<Guid> entityIds,
        string eventName,
        CancellationToken ct = default);

    Task<PagedResult<AuditLogEntryModel>> ListAsync(ListAuditLogQuery query, CancellationToken ct = default);

    /// <summary>The same entries, a keyset page at a time (ADR009).</summary>
    Task<Page<AuditLogEntryModel>> ListPageAsync(
        ListAuditLogQuery filter,
        PagingArguments paging,
        CancellationToken ct = default);

    /// <summary>
    /// How many entries of each event the query's other filters leave, its own event names set aside, so a reader
    /// picking events sees every one the trail holds.
    /// </summary>
    Task<IReadOnlyList<AuditEventCountDto>> CountByEventAsync(ListAuditLogQuery query, CancellationToken ct = default);

    /// <summary>
    /// The entries recorded before <paramref name="cutoff"/>, oldest first. Retention removes these next. Each entity
    /// keeps its newest <paramref name="keepPerEntity"/> entries, except for the types that <c>AuditLog.FloorExempt</c>
    /// names.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListRecordedBeforeAsync(
        DateTimeOffset cutoff,
        int keepPerEntity,
        int take,
        CancellationToken ct = default);

    /// <summary>When the oldest entry the trail still holds was recorded; null for an empty trail.</summary>
    Task<DateTimeOffset?> OldestRecordedAtAsync(CancellationToken ct = default);
}

/// <param name="SubjectType">
/// With <paramref name="SubjectId"/>: the trail of one subject and of everything delivered for it. A component's
/// specs, workflows and workload instances are aggregates of their own, and each writes its own entries under its own
/// id. Read from the component's id alone, "what happened to this component" would show the renames and little else,
/// because the deployment the reader asks about is in the history of three other entities. The type is the one that
/// the subject's reference carries: <c>component</c>, <c>resource</c>, <c>environment</c>.
/// </param>
/// <param name="EventNames">Entries of any of these events. Matched exactly, so a reader picks from the trail's own.</param>
/// <param name="Search">Words in an entry's sentence, or in the name its entity had when it was written.</param>
[RequiresPermission(PermissionNames.GovernanceAuditLogRead)]
public sealed record ListAuditLogQuery(
    Guid? EntityId = null,
    string? EntityType = null,
    IReadOnlyList<string>? EventNames = null,
    Guid? ActorId = null,
    ActorType? ActorType = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? SubjectType = null,
    Guid? SubjectId = null,
    int Page = Paging.DefaultPage,
    int PageSize = Paging.DefaultPageSize,
    string? Search = null)
    : IQuery<ListAuditLogQuery, PagedResult<AuditLogEntryModel>>;

internal sealed class ListAuditLogQueryHandler(IAuditLogReadStore store, AuditedWorkflows workflows)
    : IRequestHandler<ListAuditLogQuery, ValueTask<PagedResult<AuditLogEntryModel>>>
{
    public async ValueTask<PagedResult<AuditLogEntryModel>> Handle(
        ListAuditLogQuery request,
        CancellationToken cancellationToken)
    {
        var page = await store.ListAsync(request, cancellationToken);
        return page with { Items = await workflows.WithWorkflowsAsync(page.Items, cancellationToken) };
    }
}

/// <summary>The entries of <see cref="ListAuditLogQuery"/>, a keyset page at a time.</summary>
/// <remarks>The filter's <c>Page</c> and <c>PageSize</c> are not read. <c>Paging</c> says which rows.</remarks>
[RequiresPermission(PermissionNames.GovernanceAuditLogRead)]
public sealed record ListAuditLogPageQuery(ListAuditLogQuery Filter, PagingArguments Paging)
    : IQuery<ListAuditLogPageQuery, Page<AuditLogEntryModel>>;

internal sealed class ListAuditLogPageQueryHandler(IAuditLogReadStore store, AuditedWorkflows workflows)
    : IRequestHandler<ListAuditLogPageQuery, ValueTask<Page<AuditLogEntryModel>>>
{
    public async ValueTask<Page<AuditLogEntryModel>> Handle(
        ListAuditLogPageQuery request,
        CancellationToken cancellationToken)
    {
        var page = await store.ListPageAsync(request.Filter, request.Paging, cancellationToken);
        var withWorkflows = (await workflows.WithWorkflowsAsync(page.Items, cancellationToken))
            .ToDictionary(entry => entry.Id);

        return page.MapItems(request.Paging, entry => withWorkflows[entry.Id]);
    }
}

/// <summary>How many entries of one event a trail holds, for its event filter's choices.</summary>
public sealed record AuditEventCountDto(string EventName, int Count);

/// <summary>
/// Each event a trail holds, with how many entries it has, under the same filters as <see cref="ListAuditLogQuery"/>
/// but its events. The event filter offers these, rather than a box to type an exact name into.
/// </summary>
[RequiresPermission(PermissionNames.GovernanceAuditLogRead)]
public sealed record ListAuditEventCountsQuery(
    Guid? EntityId = null,
    string? EntityType = null,
    Guid? ActorId = null,
    ActorType? ActorType = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? SubjectType = null,
    Guid? SubjectId = null)
    : IQuery<ListAuditEventCountsQuery, IReadOnlyList<AuditEventCountDto>>;

internal sealed class ListAuditEventCountsQueryHandler(IAuditLogReadStore store)
    : IRequestHandler<ListAuditEventCountsQuery, ValueTask<IReadOnlyList<AuditEventCountDto>>>
{
    public async ValueTask<IReadOnlyList<AuditEventCountDto>> Handle(
        ListAuditEventCountsQuery request,
        CancellationToken cancellationToken) =>
        await store.CountByEventAsync(
            new ListAuditLogQuery(
                request.EntityId, request.EntityType, null, request.ActorId, request.ActorType,
                request.From, request.To, request.SubjectType, request.SubjectId),
            cancellationToken);
}

/// <summary>
/// The workflow that an audit entry records something about: a workflow's own entry, or an entry of one of its groups.
/// It comes with the subject whose Activity tab lists the workflow, and with the group and attempt when the entry is
/// about a group. Neither a workflow nor a group has a page of its own, so the audit log links the entry to the
/// subject's Activity tab.
/// </summary>
/// <param name="SubjectType">
/// The page the workflow is listed on: <c>environment</c>, <c>component</c>, <c>resource</c>,
/// <c>execution-target</c>, <c>credential</c> or <c>blueprint</c>.
/// </param>
public sealed record AuditedWorkflowDto(
    string SubjectType, Guid SubjectId, Guid WorkflowId, int? Attempt, string? GroupKey);

/// <summary>
/// Works out the workflow that each workflow entry and group execution entry is about
/// (<see cref="AuditedWorkflowDto"/>), so that the audit log links these entries as it links everything that has a
/// page.
/// </summary>
/// <remarks>
/// Most entries carry their workflow's subject in their payload. The entries that do not (an approval recorded, a group
/// cancelled or superseded) are found from their group execution. A check of a blueprint version opens on its
/// blueprint, where its checks are listed. When retention has removed a workflow, its entries stay, and their link
/// says that the workflow was removed.
/// </remarks>
internal sealed class AuditedWorkflows(IGroupExecutionReadStore executions, IBlueprintReader blueprints)
{
    private sealed record Facts(Guid? WorkflowId, int? Attempt, string? GroupKey, string? SubjectType, Guid? SubjectId);

    public async Task<IReadOnlyList<AuditLogEntryModel>> WithWorkflowsAsync(
        IReadOnlyList<AuditLogEntryModel> entries, CancellationToken ct)
    {
        var read = entries
            .Where(entry => entry.EntityType is AutomationEntityTypes.Workflow or AutomationEntityTypes.GroupExecution)
            .ToDictionary(entry => entry.Id, entry => FactsOf(entry));

        if (read.Count == 0)
            return entries;

        var unknown = entries
            .Where(entry => read.TryGetValue(entry.Id, out var facts) && facts.SubjectId is null
                            && entry.EntityType == AutomationEntityTypes.GroupExecution)
            .Select(entry => entry.EntityId)
            .Distinct()
            .ToList();
        var groups = await executions.GetWorkflowsOfAsync(unknown, ct);

        List<AuditLogEntryModel> found = [];

        foreach (var entry in entries)
        {
            if (!read.TryGetValue(entry.Id, out var facts))
            {
                found.Add(entry);
                continue;
            }

            if (facts.SubjectId is null && groups.TryGetValue(entry.EntityId, out var group))
                facts = new Facts(group.WorkflowId, group.Attempt, group.GroupKey, group.SubjectType, group.SubjectId);

            var workflow = await WorkflowOfAsync(facts, entry, ct);
            found.Add(workflow is null ? entry : entry with { Workflow = workflow });
        }

        return found;
    }

    private async Task<AuditedWorkflowDto?> WorkflowOfAsync(Facts facts, AuditLogEntryModel entry, CancellationToken ct)
    {
        if (facts is not { SubjectType: { } type, SubjectId: { } subject })
            return null;

        var workflowId = facts.WorkflowId
                         ?? (entry.EntityType == AutomationEntityTypes.Workflow ? entry.EntityId : null);

        if (workflowId is not { } workflow)
            return null;

        if (type == InfrastructureEntityTypes.BlueprintVersion)
        {
            if (await blueprints.GetVersionByIdAsync(subject, ct) is not { } version)
                return null;

            (type, subject) = (InfrastructureEntityTypes.Blueprint, version.BlueprintId);
        }

        return new AuditedWorkflowDto(type, subject, workflow, facts.Attempt, facts.GroupKey);
    }

    /// <summary>
    /// What an entry's payload says about its workflow, its group and its subject, as the event wrote it.
    /// </summary>
    private static Facts FactsOf(AuditLogEntryModel entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Payload))
            return new Facts(null, null, null, null, null);

        try
        {
            using var document = JsonDocument.Parse(entry.Payload);
            var root = document.RootElement;

            return new Facts(
                Read(root, "WorkflowId", element => element.TryGetGuid(out var id) ? id : (Guid?)null),
                Read(root, "Attempt", element => element.TryGetInt32(out var attempt) ? attempt : (int?)null),
                Read(root, "GroupKey", element => element.GetString()),
                Read(root, "SubjectType", element => element.GetString()),
                Read(root, "SubjectId", element => element.TryGetGuid(out var id) ? id : (Guid?)null));
        }
        catch (JsonException)
        {
            return new Facts(null, null, null, null, null);
        }

        static T? Read<T>(JsonElement root, string name, Func<JsonElement, T?> value) =>
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var element)
                                                    && element.ValueKind is not JsonValueKind.Null
                ? value(element)
                : default;
    }
}
