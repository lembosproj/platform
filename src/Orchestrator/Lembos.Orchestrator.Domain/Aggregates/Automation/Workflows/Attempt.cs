using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// One execution of a workflow over its predefined steps. A retry is the next attempt, numbered after this one
/// (ADR012).
/// </summary>
public sealed class Attempt : Entity, IVersion
{
    public Guid OwnerEntityId { get; private set; }

    public int Sequence { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Who opened it: who asked for the workflow, or who retried it.</summary>
    public Guid? CreatedById { get; private set; }

    public AttemptStatus Status { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>Why it ended as it did, where that is more than its status says.</summary>
    public string? Reason { get; private set; }

    public bool IsRunning => Status == AttemptStatus.Running;

    // EF Core
    private Attempt() { }

    internal Attempt(Guid workflowId, Guid? createdById)
    {
        Id = Guid.CreateVersion7();
        OwnerEntityId = workflowId;
        CreatedAt = DateTimeOffset.UtcNow;
        CreatedById = createdById;
        Status = AttemptStatus.Running;
    }

    void IVersion.AssignSequence(int sequence)
    {
        if (sequence < 1)
            throw new OrchestratorDomainException("An attempt's sequence starts at 1.");

        Sequence = sequence;
    }

    /// <summary>Ends it; false when it had already ended, so a redelivered ending changes nothing.</summary>
    internal bool End(AttemptStatus status, string? reason)
    {
        if (status == AttemptStatus.Running)
            throw new OrchestratorDomainException("An attempt ends as anything but running.");
        if (!IsRunning)
            return false;

        Status = status;
        Reason = reason;
        EndedAt = DateTimeOffset.UtcNow;
        return true;
    }
}
