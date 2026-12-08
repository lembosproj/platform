using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Automation;

/// <remarks>
/// No <c>Update</c>: the change tracker saves a loaded workflow and writes only the rows that changed. Attaching the
/// graph would mark every row modified and overwrite what another writer may be changing at the same time.
/// </remarks>
internal sealed class WorkflowRepository(OrchestratorDbContext context) : IWorkflowRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Workflow Add(Workflow workflow) => context.Workflows.Add(workflow).Entity;

    // Its group executions and their steps are removed by the database's cascade: they are aggregates of their own, and
    // are not loaded with it.
    public void Remove(Workflow workflow) => context.Workflows.Remove(workflow);

    public Task<Workflow?> GetAsync(Guid id, CancellationToken ct = default) =>
        Whole(context).FirstOrDefaultAsync(workflow => workflow.Id == id, ct);

    // Then by id, so two created in one tick still give one answer.
    public Task<Workflow?> GetLatestAsync(WorkflowType type, EntityRef subject, CancellationToken ct = default) =>
        Whole(context)
            .Where(workflow => workflow.Type == type && workflow.Subject == subject)
            .OrderByDescending(workflow => workflow.CreatedAt)
            .ThenByDescending(workflow => workflow.Id)
            .FirstOrDefaultAsync(ct);

    public Task<Workflow?> GetLatestAsync(EntityRef subject, CancellationToken ct = default) =>
        Whole(context)
            .Where(workflow => workflow.Subject == subject)
            .OrderByDescending(workflow => workflow.CreatedAt)
            .ThenByDescending(workflow => workflow.Id)
            .FirstOrDefaultAsync(ct);

    public Task<InspectWorkflow?> GetLatestImportAsync(EntityRef subject, CancellationToken ct = default) =>
        Whole(context)
            .OfType<InspectWorkflow>()
            .Where(inspect => inspect.Subject == subject && inspect.Import!.ForSource != null)
            .OrderByDescending(inspect => inspect.CreatedAt)
            .ThenByDescending(inspect => inspect.Id)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Workflow>> ListLatestAsync(
        WorkflowType type,
        IReadOnlyList<EntityRef> subjects,
        int take,
        CancellationToken ct = default) =>
        await Whole(context)
            .Where(workflow => workflow.Type == type && subjects.Contains(workflow.Subject))
            .OrderByDescending(workflow => workflow.CreatedAt)
            .ThenByDescending(workflow => workflow.Id)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Workflow>> ListRunningAsync(
        WorkflowType type,
        EntityRef subject,
        CancellationToken ct = default) =>
        await Whole(context)
            .Where(workflow => workflow.Type == type && workflow.Subject == subject
                               && workflow.Versions.Any(attempt => attempt.Status == AttemptStatus.Running))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Workflow>> ListRunningAsync(WorkflowType type, CancellationToken ct = default) =>
        await Whole(context)
            .Where(workflow => workflow.Type == type && workflow.Versions.Any(attempt => attempt.Status == AttemptStatus.Running))
            .ToListAsync(ct);

    public async Task<ReleaseWorkflow?> FindReleaseAsync(string name, CancellationToken ct = default) =>
        await Whole(context)
            .OfType<ReleaseWorkflow>()
            .FirstOrDefaultAsync(workflow => workflow.Name == name, ct);

    public async Task<IReadOnlyList<ReleaseWorkflow>> ListReleasesOfAsync(EntityRef artifact, CancellationToken ct = default) =>
        await Whole(context)
            .OfType<ReleaseWorkflow>()
            .Where(workflow => workflow.ArtifactRef == artifact)
            .OrderByDescending(workflow => workflow.CreatedAt)
            .ToListAsync(ct);

    public async Task<(IReadOnlyList<Workflow> Page, int Total)> PageAsync(
        WorkflowFilter filter,
        int skip,
        int take,
        CancellationToken ct = default)
    {
        var matching = Matching(context, filter);
        var total = await matching.CountAsync(ct);

        // The page's ids first, then each whole: paging a query that brings its groups and attempts would page their rows.
        var ids = await matching
            .OrderByDescending(workflow => workflow.CreatedAt)
            .ThenByDescending(workflow => workflow.Id)
            .Skip(skip)
            .Take(take)
            .Select(workflow => workflow.Id)
            .ToListAsync(ct);

        var found = await Whole(context).Where(workflow => ids.Contains(workflow.Id)).ToListAsync(ct);
        var byId = found.ToDictionary(workflow => workflow.Id);

        return ([.. ids.Where(byId.ContainsKey).Select(id => byId[id])], total);
    }

    public async Task<IReadOnlyDictionary<WorkflowType, int>> CountByTypeAsync(
        WorkflowFilter filter,
        CancellationToken ct = default) =>
        await Matching(context, filter)
            .GroupBy(workflow => workflow.Type)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, ct);

    public async Task<IReadOnlyList<Workflow>> ListForVersionAsync(
        WorkflowType type,
        EntityRef environment,
        EntityRef version,
        CancellationToken ct = default) =>
        await Whole(context)
            .Where(workflow => workflow.Type == type
                               && workflow.Subject == environment
                               && workflow.Groups.Any(group =>
                                   group is InstanceStepGroup && ((InstanceStepGroup)group).EnvironmentVersionRef == version))
            .OrderByDescending(workflow => workflow.CreatedAt)
            .ThenByDescending(workflow => workflow.Id)
            .ToListAsync(ct);

    internal static IQueryable<Workflow> Matching(OrchestratorDbContext context, WorkflowFilter filter)
    {
        var subjects = filter.Subjects;
        var types = filter.Types;
        var statuses = filter.Statuses;
        var matching = filter.Carrying is { } artifact
            ? context.Workflows.Where(workflow =>
                workflow is ReleaseWorkflow && ((ReleaseWorkflow)workflow).ArtifactRef == artifact
                && (types.Count == 0 || types.Contains(workflow.Type)))
            : context.Workflows.Where(workflow =>
                subjects.Contains(workflow.Subject) && (types.Count == 0 || types.Contains(workflow.Type)));

        return statuses.Count == 0
            ? matching
            : matching.Where(workflow => statuses.Contains(workflow.Versions
                .OrderByDescending(attempt => attempt.Sequence)
                .Select(attempt => attempt.Status)
                .FirstOrDefault()));
    }

    // Groups and attempts come with the root: a retry numbers itself off the attempts, and an execution is opened from
    // a group. In their order, which the rows otherwise come back in no particular one of.
    internal static IQueryable<Workflow> Whole(OrchestratorDbContext context) =>
        context.Workflows
            .Include(workflow => workflow.Groups.OrderBy(group => group.Order))
            .Include(workflow => workflow.Versions.OrderBy(attempt => attempt.Sequence));
}
