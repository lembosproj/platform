using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Automation;

/// <remarks>No <c>Update</c>, for the reason <see cref="WorkflowRepository"/> has none.</remarks>
internal sealed class GroupExecutionRepository(OrchestratorDbContext context) : IGroupExecutionRepository
{
    public IUnitOfWork UnitOfWork => context;

    public GroupExecution Add(GroupExecution execution) => context.GroupExecutions.Add(execution).Entity;

    // Steps come with the root: every move goes through it, and whether the group ended is read off them all.
    public Task<GroupExecution?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.GroupExecutions.Include(execution => execution.Steps)
            .FirstOrDefaultAsync(execution => execution.Id == id, ct);

    public async Task<IReadOnlyList<GroupExecution>> ListForAttemptAsync(
        Guid workflowId,
        int attempt,
        CancellationToken ct = default) =>
        await context.GroupExecutions.Include(execution => execution.Steps)
            .Where(execution => execution.WorkflowId == workflowId && execution.Attempt == attempt)
            .ToListAsync(ct);

    public Task<GroupExecution?> FindByStepAsync(Guid stepExecutionId, CancellationToken ct = default) =>
        context.GroupExecutions.Include(execution => execution.Steps)
            .FirstOrDefaultAsync(execution => execution.Steps.Any(step => step.Id == stepExecutionId), ct);

    public Task<GroupExecution?> FindHolderAsync(Guid instanceId, CancellationToken ct = default) =>
        context.GroupExecutions.Include(execution => execution.Steps)
            .FirstOrDefaultAsync(execution => execution.HoldsInstance && execution.InstanceId == instanceId, ct);

    public async Task<IReadOnlyList<GroupExecution>> ListOpenAtAsync(Guid instanceId, CancellationToken ct = default) =>
        await context.GroupExecutions.Include(execution => execution.Steps)
            .Where(execution => execution.InstanceId == instanceId && execution.EndedAt == null)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<GroupExecution>> ListEndedAtAsync(Guid instanceId, CancellationToken ct = default) =>
        await context.GroupExecutions.Include(execution => execution.Steps)
            .Where(execution => execution.InstanceId == instanceId && execution.EndedAt != null)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<GroupExecution>> ListAwaitingDependencyAsync(EntityRef dependency, CancellationToken ct = default) =>
        await context.GroupExecutions.Include(execution => execution.Steps)
            .Where(execution => execution.AwaitsDependency == dependency && execution.EndedAt == null)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<GroupExecution>> ListWaitingForApprovalAsync(CancellationToken ct = default) =>
        await context.GroupExecutions.Include(execution => execution.Steps)
            .Where(execution => execution.EndedAt == null && execution.Steps.Any(step =>
                step.Type == WorkflowStepType.EvaluatePolicy && step.Status == StepStatus.Waiting))
            .ToListAsync(ct);
}
