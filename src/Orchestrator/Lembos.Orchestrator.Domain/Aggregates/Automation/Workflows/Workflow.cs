using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// One piece of orchestrated work of one <see cref="WorkflowType"/>: every step group and step it will run, fixed
/// when it is created, and the attempts that ran them (ADR012).
/// </summary>
public abstract class Workflow : VersionedEntity<Principal, Attempt>, IAggregateRoot
{
    private readonly List<StepGroup> _groups = [];

    public WorkflowType Type { get; private set; }

    /// <summary>What the work is about, such as the target, credential or version a check reaches.</summary>
    public EntityRef Subject { get; private set; } = null!;

    public IReadOnlyList<StepGroup> Groups => _groups.AsReadOnly();

    public IReadOnlyCollection<Attempt> Attempts => Versions;

    public Attempt? LatestAttempt => LatestVersion;

    /// <summary>Whether its latest attempt still runs. A second ask for the same work waits while it does.</summary>
    public bool IsRunning => LatestAttempt is { IsRunning: true };

    /// <summary>
    /// Whether an ask still waits for its work to be made: no workflow was made after it, because there is none yet or
    /// because the ask came in while <paramref name="latest"/> ran.
    /// </summary>
    public static bool Waits(DateTimeOffset? requestedAt, Workflow? latest) =>
        requestedAt is { } asked && (latest is null || asked > latest.CreatedAt);

    // EF Core
    protected Workflow() { }

    /// <summary>Lays the work out and opens its first attempt.</summary>
    protected Workflow(WorkflowType type, EntityRef subject, IReadOnlyList<StepGroup> groups, Guid? createdById)
        : base(createdById)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(groups);

        if (groups.Count == 0)
            throw new OrchestratorDomainException("A workflow needs at least one step group.");

        var repeated = groups.GroupBy(group => group.Key, StringComparer.Ordinal).FirstOrDefault(keys => keys.Count() > 1);
        if (repeated is not null)
            throw new OrchestratorDomainException($"A workflow names step group '{repeated.Key}' twice.");

        // Laid out in an order its dependencies allow, so the groups are a graph without cycles and are reached in turn.
        foreach (var (group, index) in groups.Select((group, index) => (group, index)))
        {
            var unknown = group.DependsOn.FirstOrDefault(key => groups.Take(index).All(before => before.Key != key));
            if (unknown is not null)
            {
                throw new OrchestratorDomainException(
                    $"Step group '{group.Key}' follows '{unknown}', which is not laid out before it.");
            }
        }

        Id = Guid.CreateVersion7();
        Type = type;
        Subject = subject;
        foreach (var (group, order) in groups.Select((group, order) => (group, order)))
            group.Attach(Id, order);
        _groups.AddRange(groups);

        RaiseDomainEvent(new WorkflowCreatedDomainEvent(Id, Type.ToString(), Subject.Type, Subject.Id));
        Open(createdById);
    }

    public StepGroup? FindGroup(string key) => _groups.FirstOrDefault(group => group.Key == key);

    public Attempt? FindAttempt(int sequence) => FindVersion(sequence);

    /// <summary>Opens the next attempt over the same steps, where <see cref="EnsureCanRetry"/> allows it.</summary>
    public Attempt Retry(Guid? retriedById)
    {
        EnsureCanRetry();
        return Open(retriedById);
    }

    /// <summary>
    /// Refuses a retry while the latest attempt runs, after it succeeded or was superseded, and where
    /// <see cref="RetryRefusal"/> says the work is never retried.
    /// </summary>
    public void EnsureCanRetry()
    {
        if (RetryRefusal() is { } refusal)
            throw new OrchestratorDomainException(refusal);

        if (LatestAttempt is not { } latest)
            return;

        if (latest.IsRunning)
            throw new OrchestratorDomainException($"Attempt {latest.Sequence} is still running.");
        if (latest.Status == AttemptStatus.Succeeded)
            throw new OrchestratorDomainException($"Attempt {latest.Sequence} succeeded, so there is nothing to retry.");
        if (latest.Status == AttemptStatus.Superseded)
        {
            throw new OrchestratorDomainException(
                $"Attempt {latest.Sequence} was replaced by a newer release, so it cannot be retried.");
        }
    }

    /// <summary>Why this work is never retried, whatever its attempts came to; null where it may be.</summary>
    public virtual string? RetryRefusal() => null;

    /// <summary>
    /// Ends an attempt with the status its group executions came to. An attempt that already ended keeps its ending, so
    /// a redelivered report changes nothing.
    /// </summary>
    public void EndAttempt(int sequence, AttemptStatus status, string? reason, Guid? endedById)
    {
        var attempt = FindAttempt(sequence)
            ?? throw new OrchestratorDomainException($"Attempt {sequence} not found on workflow '{Id}'.");

        if (!attempt.End(status, reason))
            return;

        Touch(endedById);
        RaiseDomainEvent(new WorkflowAttemptEndedDomainEvent(
            Id, Type.ToString(), Subject.Type, Subject.Id, sequence, status.ToString(), reason));
    }

    private Attempt Open(Guid? openedById)
    {
        var attempt = AddVersion(new Attempt(Id, openedById), openedById);

        RaiseDomainEvent(new WorkflowAttemptStartedDomainEvent(Id, Type.ToString(), Subject.Type, Subject.Id, attempt.Sequence));
        return attempt;
    }
}
