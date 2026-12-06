using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>Reading <see cref="Workflow"/> without the means to change it.</summary>
public interface IWorkflowReader
{
    Task<Workflow?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// The workflow of <paramref name="type"/> about <paramref name="subject"/> made last, running or not. A new ask
    /// waits behind it while it runs. Once it has ended, the asks made before it count as taken by it.
    /// </summary>
    Task<Workflow?> GetLatestAsync(WorkflowType type, EntityRef subject, CancellationToken ct = default);

    /// <summary>
    /// The workflow of any type about <paramref name="subject"/> made last. It is for a subject that only one family of
    /// work is about: an inspect is the only work about a source interface, whatever tool its level is applied with.
    /// </summary>
    Task<Workflow?> GetLatestAsync(EntityRef subject, CancellationToken ct = default);

    /// <summary>
    /// The latest inspect about <paramref name="subject"/> that carried an import, however the import ended. The last
    /// import's result is on that inspect's step, and a later inspect that a check asked for carries no import.
    /// </summary>
    Task<InspectWorkflow?> GetLatestImportAsync(EntityRef subject, CancellationToken ct = default);

    Task<IReadOnlyList<Workflow>> ListLatestAsync(
        WorkflowType type,
        IReadOnlyList<EntityRef> subjects,
        int take,
        CancellationToken ct = default);

    Task<IReadOnlyList<Workflow>> ListRunningAsync(WorkflowType type, EntityRef subject, CancellationToken ct = default);

    Task<IReadOnlyList<Workflow>> ListRunningAsync(WorkflowType type, CancellationToken ct = default);

    /// <summary>The release along a path called <paramref name="name"/>; null where there is none.</summary>
    Task<ReleaseWorkflow?> FindReleaseAsync(string name, CancellationToken ct = default);

    /// <summary>The releases along a path that ship the build <paramref name="artifact"/>, newest first.</summary>
    Task<IReadOnlyList<ReleaseWorkflow>> ListReleasesOfAsync(EntityRef artifact, CancellationToken ct = default);

    Task<IReadOnlyDictionary<WorkflowType, int>> CountByTypeAsync(WorkflowFilter filter, CancellationToken ct = default);

    /// <summary>
    /// One page of the workflows <paramref name="filter"/> matches, newest first, and how many it matches in all.
    /// </summary>
    Task<(IReadOnlyList<Workflow> Page, int Total)> PageAsync(
        WorkflowFilter filter,
        int skip,
        int take,
        CancellationToken ct = default);

    /// <summary>
    /// The workflows of <paramref name="type"/> about <paramref name="environment"/> that work with the environment
    /// version <paramref name="version"/>, newest first: its previews, or the provisions that build it.
    /// </summary>
    Task<IReadOnlyList<Workflow>> ListForVersionAsync(
        WorkflowType type,
        EntityRef environment,
        EntityRef version,
        CancellationToken ct = default);
}

/// <summary>Which workflows a list of work shows.</summary>
/// <param name="Subjects">The workflows about any of these.</param>
/// <param name="Types">Only these types; empty for every type.</param>
/// <param name="Statuses">Only those whose latest attempt has one of these statuses; empty for any.</param>
/// <param name="Carrying">
/// In place of <paramref name="Subjects"/>, the releases that carry this build, whatever they are about: a build's own
/// work. Null for a subject's.
/// </param>
public sealed record WorkflowFilter(
    IReadOnlyList<EntityRef> Subjects,
    IReadOnlyList<WorkflowType> Types,
    IReadOnlyList<AttemptStatus> Statuses,
    EntityRef? Carrying = null);

public interface IWorkflowRepository : IRepository<Workflow>, IWorkflowReader
{
    Workflow Add(Workflow workflow);

    /// <summary>
    /// Removes a workflow with its attempts, its groups, and their executions and steps. Retention does this with the
    /// drift checks it no longer keeps (<see cref="DriftCheckRetention"/>). Its audit entries stay.
    /// </summary>
    void Remove(Workflow workflow);
}

/// <summary>Reading <see cref="GroupExecution"/> without the means to change it.</summary>
public interface IGroupExecutionReader
{
    Task<GroupExecution?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Every group execution of one attempt, in no particular order.</summary>
    Task<IReadOnlyList<GroupExecution>> ListForAttemptAsync(Guid workflowId, int attempt, CancellationToken ct = default);

    Task<GroupExecution?> FindByStepAsync(Guid stepExecutionId, CancellationToken ct = default);

    /// <summary>The group execution that holds the instance now; null when it is free (ADR012).</summary>
    Task<GroupExecution?> FindHolderAsync(Guid instanceId, CancellationToken ct = default);

    /// <summary>
    /// The group executions at the instance <paramref name="instanceId"/> that have not ended: the one that holds it,
    /// and those waiting to hold it. A waiting one is a group that follows another group of its workflow, or a
    /// published environment version's provision waiting for its turn.
    /// </summary>
    Task<IReadOnlyList<GroupExecution>> ListOpenAtAsync(Guid instanceId, CancellationToken ct = default);

    /// <summary>
    /// The group executions at the instance <paramref name="instanceId"/> that have ended, of any workflow: what an
    /// adoption reads to tell this instance's own leftovers from what something else made (<see cref="Adoption"/>).
    /// </summary>
    Task<IReadOnlyList<GroupExecution>> ListEndedAtAsync(Guid instanceId, CancellationToken ct = default);

    /// <summary>The open release destinations waiting for <paramref name="dependency"/> to be built (ADR015).</summary>
    Task<IReadOnlyList<GroupExecution>> ListAwaitingDependencyAsync(EntityRef dependency, CancellationToken ct = default);

    /// <summary>
    /// The open group executions with a policy step that waits for people to agree, for any policy. Which policies each
    /// waits for is the group's to say (<see cref="GroupExecution.ReleaseApprovalsOf"/>).
    /// </summary>
    Task<IReadOnlyList<GroupExecution>> ListWaitingForApprovalAsync(CancellationToken ct = default);
}

public interface IGroupExecutionRepository : IRepository<GroupExecution>, IGroupExecutionReader
{
    GroupExecution Add(GroupExecution execution);
}
