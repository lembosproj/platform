using Microsoft.EntityFrameworkCore;

namespace Lembos.WorkflowTriggers;

internal sealed class WorkflowTriggerWriter<TContext>(TContext context) : IWorkflowTriggerWriter
    where TContext : DbContext, IWorkflowTriggerContext
{
    public void Enqueue(WorkflowTrigger trigger) => context.WorkflowTriggers.Add(trigger);
}
