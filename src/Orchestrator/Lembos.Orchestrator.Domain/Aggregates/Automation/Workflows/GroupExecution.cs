using Lembos.Core;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>What one step of a group did in one attempt.</summary>
public sealed class StepExecution : Entity
{
    public string StepKey { get; private set; } = null!;

    public WorkflowStepType Type { get; private set; }

    public StepStatus Status { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>Why the step could not do its work, where it failed.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// Why nothing was done, where the step was skipped, inactive or cancelled; what it waits on, while it is waiting.
    /// </summary>
    public string? Reason { get; private set; }

    /// <summary>
    /// When an interrupted step is due to be tried again, as the worker that waits it out said; null while it is not
    /// waiting to be tried again, or where the next try starts straight away.
    /// </summary>
    public DateTimeOffset? RetryAt { get; private set; }

    private readonly List<string> _dependsOn = [];

    public IReadOnlyList<string> DependsOn => _dependsOn.AsReadOnly();

    /// <summary>What it found once it succeeded; while it runs, how far it got, where it reports as it goes.</summary>
    public StepReport? Report { get; private set; }

    /// <summary>Where this step's output is stored once it ends; null if it printed nothing (ADR013).</summary>
    public TranscriptSeal? Transcript { get; private set; }

    /// <summary>When retention removed the transcript, keeping only its beginning and end; null while kept.</summary>
    public DateTimeOffset? TranscriptRemovedAt { get; private set; }

    /// <summary>The policy that removed it, as it was worded then, such as <c>Kept for 90 days</c>.</summary>
    public string? TranscriptRemovalPolicy { get; private set; }

    /// <inheritdoc cref="TranscriptExcerpt"/>
    public string? TranscriptHead { get; private set; }

    /// <inheritdoc cref="TranscriptExcerpt"/>
    public string? TranscriptTail { get; private set; }

    /// <summary>How many lines were removed between the kept beginning and end; zero while it is kept.</summary>
    public long TranscriptOmittedLines { get; private set; }

    public bool IsEnded => Status is not (StepStatus.Pending or StepStatus.Running or StepStatus.Waiting);

    /// <summary>Whether the steps that follow it may do their work: it did its own, or nothing needed it to.</summary>
    public bool HasPassed => Status is StepStatus.Succeeded or StepStatus.Skipped or StepStatus.Inactive;

    // EF Core
    private StepExecution() { }

    internal StepExecution(Step step)
    {
        Id = Guid.CreateVersion7();
        StepKey = step.Key;
        Type = step.Type;
        Status = StepStatus.Pending;
        _dependsOn.AddRange(step.DependsOn);
    }

    internal bool Seal(TranscriptSeal transcript)
    {
        if (Transcript == transcript)
            return false;

        Transcript = transcript;
        return true;
    }

    /// <summary>
    /// Whether retention may remove its transcript now: it ended at least <paramref name="keptFor"/> ago, kept a
    /// transcript, and that has not gone already. Zero keeps every transcript.
    /// </summary>
    internal bool IsTranscriptDue(TimeSpan keptFor, DateTimeOffset now) =>
        keptFor > TimeSpan.Zero
        && IsEnded
        && Transcript is not null
        && TranscriptRemovedAt is null
        && CompletedAt is { } completed
        && completed + keptFor <= now;

    internal bool RemoveTranscript(TranscriptExcerpt excerpt, TimeSpan keptFor, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(excerpt);

        if (TranscriptRemovedAt is not null)
            return false;

        if (!IsTranscriptDue(keptFor, now))
        {
            throw new OrchestratorDomainException(
                $"The transcript of step '{StepKey}' is not due for removal under \"{Retention.Describe(keptFor)}\": "
                + "only a step that ended at least that long ago, and kept a transcript, has one to remove.");
        }

        TranscriptRemovedAt = now;
        TranscriptRemovalPolicy = Retention.Describe(keptFor);
        TranscriptHead = excerpt.Head;
        TranscriptTail = excerpt.Tail;
        TranscriptOmittedLines = excerpt.OmittedLines;
        return true;
    }

    internal bool Start()
    {
        if (Status == StepStatus.Running)
            return false;

        EnsureNotEnded("started");

        Status = StepStatus.Running;
        StartedAt = DateTimeOffset.UtcNow;
        Reason = null;
        RetryAt = null;
        return true;
    }

    /// <summary>
    /// Holds it on something outside it, saying what, with what it has collected so far where it collects something.
    /// The same wait again changes nothing.
    /// </summary>
    internal bool Wait(string waitingOn, StepReport? report = null)
    {
        if (string.IsNullOrWhiteSpace(waitingOn))
            throw new OrchestratorDomainException($"Step '{StepKey}' needs to say what it waits on.");
        if (report is not null && report.Type != Type)
            throw new OrchestratorDomainException($"Step '{StepKey}' is {Article.Before(Type)} step and reports as one, not as {Article.Before(report.Type)}.");
        if (Status == StepStatus.Waiting && Reason == waitingOn && (report is null || report == Report))
            return false;

        EnsureNotEnded("held");

        Status = StepStatus.Waiting;
        RetryAt = null;
        StartedAt ??= DateTimeOffset.UtcNow;
        Reason = waitingOn;
        Report = report ?? Report;
        return true;
    }

    /// <summary>Ended by a person saying no, with what it had collected and who said no.</summary>
    internal bool Reject(string reason, StepReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (Status == StepStatus.Rejected)
            return false;

        EnsureNotEnded("rejected");

        Status = StepStatus.Rejected;
        RetryAt = null;
        CompletedAt = DateTimeOffset.UtcNow;
        Reason = reason;
        Report = report;
        return true;
    }

    /// <summary>How far a running step got: it is started if it was not, and stays running.</summary>
    internal bool Progress(StepReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.Type != Type)
            throw new OrchestratorDomainException($"Step '{StepKey}' is {Article.Before(Type)} step and reports as one, not as {Article.Before(report.Type)}.");
        if (Status == StepStatus.Running && report == Report)
            return false;

        EnsureNotEnded("moved on");

        Status = StepStatus.Running;
        RetryAt = null;
        StartedAt ??= DateTimeOffset.UtcNow;
        Reason = null;
        Report = report;
        return true;
    }

    internal bool Complete(StepReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.Type != Type)
            throw new OrchestratorDomainException($"Step '{StepKey}' is {Article.Before(Type)} step and reports as one, not as {Article.Before(report.Type)}.");
        if (Status == StepStatus.Succeeded && report == Report)
            return false;

        EnsureNotEnded("completed");

        Status = StepStatus.Succeeded;
        RetryAt = null;
        StartedAt ??= DateTimeOffset.UtcNow;
        CompletedAt = DateTimeOffset.UtcNow;
        Reason = null;
        Report = report;
        return true;
    }

    /// <summary>Ends it as failed, saying why, with what it found where that is the reason it failed.</summary>
    internal bool Fail(string error, StepReport? report = null)
    {
        if (string.IsNullOrWhiteSpace(error))
            throw new OrchestratorDomainException($"Step '{StepKey}' needs to say why it failed.");
        if (report is not null && report.Type != Type)
            throw new OrchestratorDomainException($"Step '{StepKey}' is {Article.Before(Type)} step and reports as one, not as {Article.Before(report.Type)}.");
        if (Status == StepStatus.Failed)
            return false;

        EnsureNotEnded("failed");

        Status = StepStatus.Failed;
        RetryAt = null;
        StartedAt ??= DateTimeOffset.UtcNow;
        CompletedAt = DateTimeOffset.UtcNow;
        Error = error;
        Report = report ?? Report;
        return true;
    }

    /// <summary>
    /// Ends it without doing its work, saying why: skipped as unneeded, inactive as not applying, cancelled as not to
    /// be done after all, or superseded as taken over by a newer release.
    /// </summary>
    /// <param name="report">What the step found if it looked before passing over: a policy step's checkpoint.</param>
    internal bool Pass(StepStatus status, string reason, StepReport? report = null)
    {
        if (status is not (StepStatus.Skipped or StepStatus.Inactive or StepStatus.Cancelled or StepStatus.Superseded))
        {
            throw new OrchestratorDomainException(
                $"Step '{StepKey}' is passed over as skipped, inactive, cancelled or superseded, not as {status}.");
        }
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException($"Step '{StepKey}' needs to say why it was passed over.");
        if (Status == status)
            return false;

        EnsureNotEnded("passed over");

        Status = status;
        RetryAt = null;
        CompletedAt = DateTimeOffset.UtcNow;
        Reason = reason;
        Report = report ?? Report;
        return true;
    }

    /// <summary>Skipped as it is made, because its group passed in an earlier attempt and is not run again.</summary>
    internal void Carry(string reason)
    {
        Status = StepStatus.Skipped;
        RetryAt = null;
        CompletedAt = DateTimeOffset.UtcNow;
        Reason = reason;
    }

    /// <summary>What an interrupted step says while it waits to be tried again.</summary>
    public const string InterruptedReason =
        "The worker running it went away. It is tried again from the start on the next worker.";

    /// <summary>Back to pending because the worker running it went away; it is retried inside the attempt.</summary>
    /// <remarks>
    /// It keeps when it first started and says why, so a reader sees that it was at work and what happens next, not a
    /// step that never ran.
    /// </remarks>
    internal bool Interrupt(DateTimeOffset? retryAt)
    {
        if (Status != StepStatus.Running)
            return false;

        Status = StepStatus.Pending;
        Reason = InterruptedReason;
        RetryAt = retryAt;
        return true;
    }

    private void EnsureNotEnded(string asked)
    {
        if (IsEnded)
            throw new OrchestratorDomainException($"Step '{StepKey}' already ended {Status} and cannot be {asked}.");
    }
}

/// <summary>What one <see cref="StepGroup"/> did in one attempt: an execution per step (ADR012).</summary>
/// <remarks>Every move is idempotent by state: the activities that report here run at least once (ADR007).</remarks>
public sealed class GroupExecution : AuditableEntity<Principal>, IAggregateRoot
{
    private readonly List<StepExecution> _steps = [];

    public Guid WorkflowId { get; private set; }

    /// <summary>Its workflow's type, so the trigger that starts the group's work does not load the workflow.</summary>
    public WorkflowType WorkflowType { get; private set; }

    public int Attempt { get; private set; }

    public string GroupKey { get; private set; } = null!;

    /// <summary>Its workflow's subject, kept here so that a page following the subject hears every step move.</summary>
    public EntityRef Subject { get; private set; } = null!;

    public IReadOnlyList<StepExecution> Steps => _steps.AsReadOnly();

    /// <summary>How many times a worker went away mid-step, each retried inside this attempt.</summary>
    public int Interruptions { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>When every group before it had passed, and its steps could do their work; null until then.</summary>
    public DateTimeOffset? ReachedAt { get; private set; }

    public bool IsReached => ReachedAt is not null;

    /// <summary>The type of its group, so what starts its work can tell a tool's group from a drain.</summary>
    public StepGroupType GroupType { get; private set; }

    /// <summary>The instance its group holds (<see cref="StepGroup.Holds"/>); null if it holds none.</summary>
    public Guid? InstanceId { get; private set; }

    /// <summary>
    /// Whether it holds its instance: reached and not yet ended. It is stored, because a unique index over it is the
    /// instance lease (ADR012).
    /// </summary>
    public bool HoldsInstance { get; private set; }

    /// <summary>How long it waits before its work starts, from a teardown group's grace; null for none.</summary>
    public TimeSpan? Grace { get; private set; }

    /// <summary>When the grace ends, counted from when it was reached, so a retry waits again. Null for none.</summary>
    public DateTimeOffset? NotBefore { get; private set; }

    /// <summary>Why a person asked it to stop, where somebody did.</summary>
    public string? CancellationReason { get; private set; }

    /// <summary>When a person asked it to stop while a step ran; null when nobody did, or it stopped at once.</summary>
    public DateTimeOffset? CancelRequestedAt { get; private set; }

    /// <summary>The component or resource a release's destination waits to be built; null otherwise (ADR015).</summary>
    public EntityRef? AwaitsDependency { get; private set; }

    private readonly List<ResourceImport> _imports = [];

    /// <summary>
    /// What its tool brings under the state before it plans, as a person asked when the attempt before found these
    /// resources standing outside the state (ADR012). Its plan shows each as an import, so approval sees it.
    /// </summary>
    public IReadOnlyList<ResourceImport> Imports => _imports.AsReadOnly();

    public StepStatus Status =>
        _steps.Any(step => step.Status == StepStatus.Failed) ? StepStatus.Failed
        : _steps.Any(step => step.Status == StepStatus.Rejected) ? StepStatus.Rejected
        : _steps.All(step => step.Status == StepStatus.Pending) ? StepStatus.Pending
        : !_steps.All(step => step.IsEnded)
            ? _steps.Any(step => step.Status == StepStatus.Waiting) && _steps.All(step => step.Status != StepStatus.Running)
                ? StepStatus.Waiting
                : StepStatus.Running
        : _steps.Any(step => step.Status == StepStatus.Superseded) ? StepStatus.Superseded
        : _steps.Any(step => step.Status == StepStatus.Cancelled) ? StepStatus.Cancelled
        : _steps.All(step => step.Status == StepStatus.Inactive) ? StepStatus.Inactive
        : StepStatus.Succeeded;

    public bool IsEnded => _steps.All(step => step.IsEnded);

    /// <summary>Whether the groups after it may be reached: it succeeded, or nothing in it applied.</summary>
    public bool HasPassed => IsEnded && Status is StepStatus.Succeeded or StepStatus.Inactive;

    // EF Core
    private GroupExecution() { }

    /// <param name="nothingStands">
    /// For a teardown group, whether what it destroys is known to hold no resources any more. It then waits out no
    /// grace: there is nothing to lose.
    /// </param>
    public GroupExecution(Workflow workflow, Attempt attempt, StepGroup group, Guid? createdById, bool nothingStands = false)
        : this(workflow, attempt, group, createdById, reach: true, nothingStands)
    {
    }

    private GroupExecution(
        Workflow workflow, Attempt attempt, StepGroup group, Guid? createdById, bool reach, bool nothingStands = false)
        : base(createdById)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentNullException.ThrowIfNull(group);

        if (attempt.OwnerEntityId != workflow.Id || group.WorkflowId != workflow.Id)
            throw new OrchestratorDomainException("A group execution is of a group and an attempt of the same workflow.");

        Id = Guid.CreateVersion7();
        WorkflowId = workflow.Id;
        WorkflowType = workflow.Type;
        Attempt = attempt.Sequence;
        GroupKey = group.Key;
        Subject = workflow.Subject;
        GroupType = group.Type;
        InstanceId = group.Holds?.Id;
        Grace = nothingStands ? null : (group as TeardownStepGroup)?.Grace;
        _steps.AddRange(group.Steps.Select(step => new StepExecution(step)));

        if (nothingStands && _steps.FirstOrDefault(step => step.Type == WorkflowStepType.AwaitGrace) is { } waiting)
            waiting.Pass(StepStatus.Inactive, "Its state records no resources, so there is nothing to wait for.");

        // A group that depends on no other group is reached at once. The event tells the trigger to start its work.
        if (reach && group.DependsOn.Count == 0)
            MarkReached();
    }

    /// <summary>
    /// Brings <paramref name="imports"/> under its tool's state when it plans. Only before any of its steps has begun,
    /// since a plan already made would not hold them.
    /// </summary>
    public void Import(IReadOnlyList<ResourceImport> imports)
    {
        ArgumentNullException.ThrowIfNull(imports);

        // A teardown imports too: what it lost track of is then destroyed with the rest.
        if (GroupType is not (StepGroupType.Provision or StepGroupType.Release or StepGroupType.Teardown))
            throw new OrchestratorDomainException("Only work that applies at an instance imports resources into its state.");

        if (_steps.Any(step => step.Status != StepStatus.Pending))
            throw new OrchestratorDomainException("Resources are imported before the work plans, and this work has begun.");

        foreach (var import in imports)
        {
            if (_imports.Any(existing => existing.Address == import.Address))
                throw new OrchestratorDomainException($"'{import.Address}' is imported once.");

            // A teardown's plan destroys, and a replacement makes the resource again.
            if (import.Replace && GroupType == StepGroupType.Teardown)
                throw new OrchestratorDomainException($"A teardown destroys what it imports, so it does not replace '{import.Address}'.");

            _imports.Add(import);
        }
    }

    /// <summary>
    /// A group that passed in attempt <paramref name="passedIn"/>, carried into a retry. It ends at once with every
    /// step skipped, raises nothing and holds no instance.
    /// </summary>
    public static GroupExecution CarriedOver(Workflow workflow, Attempt attempt, StepGroup group, int passedIn, Guid? createdById)
    {
        var execution = new GroupExecution(workflow, attempt, group, createdById, reach: false);
        var reason = $"Succeeded in attempt {passedIn}.";

        foreach (var step in execution._steps)
            step.Carry(reason);

        execution.ReachedAt = DateTimeOffset.UtcNow;
        execution.EndedAt = execution.ReachedAt;
        return execution;
    }

    public StepExecution? FindStep(string stepKey) => _steps.FirstOrDefault(step => step.StepKey == stepKey);

    public void StartStep(string stepKey, Guid? byId) =>
        Work(stepKey, byId, step => step.Start());

    public void CompleteStep(string stepKey, StepReport report, Guid? byId) =>
        Work(stepKey, byId, step => step.Complete(report));

    /// <summary>What a policy step says where no policy applies to the work.</summary>
    public const string NoPolicyApplies = "No policy applies here.";

    /// <summary>
    /// Ends a policy step with what policy said. Where no policy applies, the step is inactive and says so, and keeps
    /// the report of which checkpoint was asked, so a reader does not take it for a check that passed. The caller fails
    /// the step on a verdict that blocks.
    /// </summary>
    public void CompletePolicyStep(string stepKey, EvaluatePolicyReport report, Guid? byId)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.Verdicts.Count == 0)
            Move(stepKey, byId, step => step.Pass(StepStatus.Inactive, NoPolicyApplies, report));
        else
            CompleteStep(stepKey, report, byId);
    }

    /// <summary>Records how far a running step got, for one whose work arrives in parts.</summary>
    public void ReportStepProgress(string stepKey, StepReport report, Guid? byId) =>
        Work(stepKey, byId, step => step.Progress(report));

    /// <summary>Holds a reached step on something outside the workflow: an approval, the queue, a freeze.</summary>
    /// <param name="report">What it has found so far, where it says more than what it waits on.</param>
    public void WaitStep(string stepKey, string waitingOn, Guid? byId, StepReport? report = null) =>
        Work(stepKey, byId, step => step.Wait(waitingOn, report));

    /// <summary>
    /// Holds a release's destination while a component or resource its version reads is not built where it deploys,
    /// saying what it waits for (ADR015). Where nothing is building it, only a person can end the wait, so the
    /// release's owners are told when this wait starts.
    /// </summary>
    /// <param name="nothingBuilds">Whether no work is building the dependency there.</param>
    public void WaitForDependency(
        string stepKey,
        string waitingOn,
        EntityRef dependency,
        string dependencyName,
        bool nothingBuilds,
        Guid? byId,
        StepReport? report = null)
    {
        if (GroupType != StepGroupType.Destination)
            throw new OrchestratorDomainException($"Group '{GroupKey}' is not a release's destination, so it waits for no dependency.");

        var started = false;
        Work(stepKey, byId, step => started = step.Wait(waitingOn, report));
        AwaitsDependency = dependency;

        if (started && nothingBuilds)
        {
            RaiseDomainEvent(new DestinationAwaitsDependencyDomainEvent(
                Id, WorkflowId, Attempt, GroupKey, stepKey, Subject.Type, Subject.Id, dependency.Type, dependency.Id,
                dependencyName, waitingOn));
        }
    }

    /// <summary>Reached once every group before it passed (<see cref="WorkflowGraph"/>).</summary>
    /// <param name="instanceId">The instance of a release's group, bound only when its destination was entered.</param>
    public void Reach(Guid? byId, Guid? instanceId = null)
    {
        if (IsReached)
            return;

        InstanceId ??= instanceId;
        MarkReached();
        Touch(byId);
    }

    public void Supersede(string reason, Guid? byId)
    {
        if (IsEnded)
            return;

        foreach (var step in _steps.Where(step => !step.IsEnded).ToList())
            Move(step.StepKey, byId, open => open.Pass(StepStatus.Superseded, reason));

        RaiseDomainEvent(new GroupExecutionSupersededDomainEvent(
            Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, reason));
    }

    private void MarkReached()
    {
        ReachedAt = DateTimeOffset.UtcNow;
        HoldsInstance = InstanceId is not null;

        // The grace starts here, so the work it holds back starts with it: the event says when.
        if (Grace is { } grace && _steps.FirstOrDefault(step => step.Type == WorkflowStepType.AwaitGrace) is { } waiting)
        {
            NotBefore = ReachedAt + grace;
            // The time is the report's, which a reader sees in their own zone; said here too, it was said twice.
            waiting.Wait("Waits out the grace its retention declares before anything is destroyed.",
                new AwaitGraceReport(NotBefore.Value));
        }

        RaiseDomainEvent(new GroupExecutionReachedDomainEvent(
            Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, Subject.Type, Subject.Id, InstanceId, NotBefore,
            GroupType.ToString()));
    }

    public void PassGrace(DateTimeOffset now, Guid? byId)
    {
        if (_steps.FirstOrDefault(step => step.Type == WorkflowStepType.AwaitGrace) is not { IsEnded: false } waiting)
            return;

        if (NotBefore is { } notBefore && now < notBefore)
            throw new OrchestratorDomainException($"Group '{GroupKey}' waits out its grace until {notBefore:yyyy-MM-dd HH:mm} UTC.");

        Work(waiting.StepKey, byId, step => step.Complete(new AwaitGraceReport(NotBefore ?? now)));
    }

    /// <summary>
    /// A person ends the grace before its time, so the destroy is planned now (ADR012). The reason is kept on the step
    /// and in the audit log. The destroy still asks decommission policy, so a policy that asks for approval still holds.
    /// </summary>
    /// <remarks>
    /// Only a grace being waited out can be skipped: before the group is reached the wait has not started, and once it
    /// ended there is nothing left to skip. Asked again once skipped, it changes nothing.
    /// </remarks>
    public void SkipGrace(string reason, Guid byId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("Say why the grace is skipped: the audit log keeps the reason.");

        if (_steps.FirstOrDefault(step => step.Type == WorkflowStepType.AwaitGrace) is not { } waiting)
            throw new OrchestratorDomainException($"Group '{GroupKey}' waits out no grace.");

        if (waiting.Status == StepStatus.Skipped)
            return;

        if (waiting.Status != StepStatus.Waiting)
        {
            throw new OrchestratorDomainException(waiting.IsEnded
                ? $"The grace of group '{GroupKey}' has ended already."
                : $"The grace of group '{GroupKey}' has not started: the groups before it have not passed.");
        }

        var said = reason.Trim();

        Work(waiting.StepKey, byId, step => step.Pass(
            StepStatus.Skipped, $"Grace skipped: {said}", new AwaitGraceReport(NotBefore ?? DateTimeOffset.UtcNow)));

        RaiseDomainEvent(new GroupExecutionGraceSkippedDomainEvent(
            Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, said));
    }

    /// <summary>
    /// Ends every step not yet ended as cancelled, saying why: a group before it that will not pass, a step a person
    /// said no to, or a person's cancel once nothing runs.
    /// </summary>
    public void Cancel(string reason, Guid? byId)
    {
        foreach (var step in _steps.Where(step => !step.IsEnded).ToList())
            Move(step.StepKey, byId, open => open.Pass(StepStatus.Cancelled, reason));
    }

    /// <summary>Whether nothing runs in it: no step is running, so a cancel ends it at once.</summary>
    public bool IsAtRest => _steps.All(step => step.Status != StepStatus.Running);

    /// <summary>
    /// A person asks it to stop (ADR012). At rest, it ends at once. While a step runs, it asks the worker to stop the
    /// tool, and the worker ends the step with what the tool printed.
    /// </summary>
    public void RequestCancel(string reason, Guid byId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A cancel must say why.");
        if (IsEnded)
            throw new OrchestratorDomainException($"Group '{GroupKey}' already ended {Status}, so there is nothing to cancel.");
        if (CancelRequestedAt is not null)
            return;

        CancellationReason = reason.Trim();
        var atRest = IsAtRest;

        if (!atRest)
            CancelRequestedAt = DateTimeOffset.UtcNow;

        Touch(byId);
        RaiseDomainEvent(new GroupExecutionCancellationRequestedDomainEvent(
            Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, CancellationReason, atRest));

        if (atRest)
            Cancel($"Cancelled: {CancellationReason}", byId);
    }

    // ── Policy's approvals ──

    /// <summary>
    /// Ends a policy step with what policy said, or holds it for the people its verdicts ask to agree (ADR006). Where
    /// they ask for nobody, it ends as <see cref="CompletePolicyStep"/> ends it. Otherwise it waits, saying for whom.
    /// </summary>
    /// <param name="shortfall">
    /// Why the people who may approve, other than the person who asked, cannot give every approval still owed, where
    /// that is so (<see cref="PolicyApprovals.ShortfallAmong"/>). The step shows it after what it waits for.
    /// </param>
    public void AskApprovals(string stepKey, EvaluatePolicyReport report, Guid? byId, string? shortfall = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var step = RequirePolicyStep(stepKey);

        // Asked already: asking again would start the count over and lose who has agreed.
        if (step is { Status: StepStatus.Waiting, Report: EvaluatePolicyReport { Approvals: not null } })
            return;

        var requirements = report.Asks;

        if (requirements.Count == 0)
        {
            CompletePolicyStep(stepKey, report, byId);
            return;
        }

        var approvals = new PolicyApprovals(requirements, []);
        var waitingOn = shortfall is null ? approvals.WaitingOn : $"{approvals.WaitingOn} {shortfall}";

        Work(stepKey, byId, open => open.Wait(waitingOn, report with { Approvals = approvals }));

        if (step.Status == StepStatus.Waiting)
        {
            RaiseDomainEvent(new ApprovalAskedDomainEvent(
                Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, stepKey, Subject.Type, Subject.Id,
                requirements.Sum(requirement => requirement.Required), GroupType.ToString()));
        }
    }

    /// <summary>
    /// Whether <paramref name="userId"/>, standing at <paramref name="standing"/> toward the work's owner, could agree
    /// for <paramref name="policyId"/> at the step now. The caller checks that they hold the approve permission.
    /// </summary>
    public bool CanBeApprovedBy(string stepKey, Guid policyId, Guid userId, OwnerStanding standing, Guid? requestedById) =>
        ApprovalRefusalFor(stepKey, policyId, userId, standing, requestedById) is null;

    /// <summary>
    /// Why <paramref name="userId"/> could not agree for <paramref name="policyId"/> at the step now; null where they
    /// could. The same reasons an approval they sent would be refused with.
    /// </summary>
    public string? ApprovalRefusalFor(string stepKey, Guid policyId, Guid userId, OwnerStanding standing, Guid? requestedById) =>
        FindStep(stepKey) is { Status: StepStatus.Waiting, Report: EvaluatePolicyReport { Approvals: { } approvals } }
            ? approvals.RefusalFor(policyId, userId, standing, requestedById)
            : $"Step '{stepKey}' is not waiting for anybody to agree.";

    /// <summary>Whether <paramref name="userId"/> could agree now for any policy that still waits.</summary>
    public bool CanBeApprovedBy(string stepKey, Guid userId, OwnerStanding standing, Guid? requestedById) =>
        FindStep(stepKey) is { Status: StepStatus.Waiting, Report: EvaluatePolicyReport { Approvals: { } approvals } }
        && approvals.Requirements.Any(requirement =>
            approvals.RefusalFor(requirement.PolicyId, userId, standing, requestedById) is null);

    /// <summary>Whether <paramref name="userId"/> could say no for <paramref name="policyId"/> now.</summary>
    public bool CanBeRejectedBy(string stepKey, Guid policyId, Guid userId, OwnerStanding standing, Guid? requestedById) =>
        FindStep(stepKey) is { Status: StepStatus.Waiting, Report: EvaluatePolicyReport { Approvals: { } approvals } }
        && approvals.RejectionRefusalFor(policyId, userId, standing, requestedById) is null;

    /// <summary>
    /// Records what one person decided at a policy step that waits for approvals, for every policy they decided at once
    /// (ADR006). A no for any policy rejects the step, and the agreements sent with it are not recorded.
    /// </summary>
    /// <remarks>
    /// The person judged one plan, so they decide every policy in one action. With an Approve and a Reject button on
    /// every row, one wrong press would send the wrong decision.
    /// </remarks>
    /// <param name="decisions">Each policy decided, and whether the person agrees for it.</param>
    /// <param name="comment">Recorded with each agreement.</param>
    /// <param name="reason">Why the step is refused; required where any decision says no.</param>
    public void Decide(
        string stepKey,
        IReadOnlyList<(Guid PolicyId, bool Agrees)> decisions,
        Guid deciderId,
        string? comment,
        string? reason,
        OwnerStanding standing,
        Guid? requestedById)
    {
        ArgumentNullException.ThrowIfNull(decisions);

        if (decisions.Count == 0)
            throw new OrchestratorDomainException("Decide for at least one policy.");
        if (decisions.DistinctBy(decision => decision.PolicyId).Count() != decisions.Count)
            throw new OrchestratorDomainException("Each policy is decided once.");

        if (decisions.Where(decision => !decision.Agrees).Select(decision => (Guid?)decision.PolicyId).FirstOrDefault()
            is { } refused)
        {
            Reject(stepKey, refused, deciderId, standing, requestedById, reason ?? string.Empty);
            return;
        }

        foreach (var (policyId, _) in decisions)
            Approve(stepKey, policyId, deciderId, comment, standing, requestedById);
    }

    /// <param name="standing">Where the approver stands toward the work's owner, read by the caller.</param>
    /// <param name="requestedById">Who asked for the work. That person never approves it.</param>
    public void Approve(
        string stepKey, Guid policyId, Guid approverId, string? comment, OwnerStanding standing, Guid? requestedById)
    {
        var (step, report, approvals) = RequireWaitingApprovals(stepKey);

        if (approvals.RefusalFor(policyId, approverId, standing, requestedById) is { } refusal)
            throw new OrchestratorDomainException(refusal);

        var approved = approvals.With(policyId, approverId, comment, DateTimeOffset.UtcNow);
        var recorded = report with { Approvals = approved };

        // Whether another policy still waiting would take this person too, so their notification stays open for it.
        var stillAsked = !approved.IsMet && approved.Requirements.Any(requirement =>
            approved.RefusalFor(requirement.PolicyId, approverId, standing, requestedById) is null);

        RaiseDomainEvent(new StepApprovalRecordedDomainEvent(
            Id, WorkflowId, Attempt, GroupKey, step.StepKey, approverId, approved.Approvals.Count, policyId, stillAsked));

        if (!approved.IsMet)
        {
            Work(stepKey, approverId, open => open.Wait(approved.WaitingOn, recorded));
            return;
        }

        Work(stepKey, approverId, open => open.Complete(recorded));
        RaiseDomainEvent(new StepApprovedDomainEvent(
            Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, stepKey, Subject.Type, Subject.Id,
            approved.Approvals.Count, GroupType.ToString()));
    }

    /// <param name="standing">Where the person stands toward the work's owner, read by the caller.</param>
    public void Reject(
        string stepKey, Guid policyId, Guid rejectedById, OwnerStanding standing, Guid? requestedById, string reason)
    {
        var (_, report, approvals) = RequireWaitingApprovals(stepKey);

        if (rejectedById == Guid.Empty)
            throw new OrchestratorDomainException("Who said no is required.");
        if (approvals.RejectionRefusalFor(policyId, rejectedById, standing, requestedById) is { } refusal)
            throw new OrchestratorDomainException(refusal);

        var rejected = approvals.RejectedBy(policyId, rejectedById, reason);

        Move(stepKey, rejectedById, open => open.Reject($"Rejected: {rejected.RejectedBecause}", report with { Approvals = rejected }));
        RaiseDomainEvent(new StepRejectedDomainEvent(
            Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, stepKey, Subject.Type, Subject.Id,
            rejectedById, rejected.RejectedBecause!, policyId));

        Cancel(
            GroupType == StepGroupType.Destination
                ? "Not reached: the release going in was rejected."
                : "Not reached: the plan was rejected.",
            rejectedById);
    }

    /// <summary>
    /// Where a policy step of this group waits for <paramref name="policyId"/>'s approvals: the other policies it would
    /// still wait for, by name, were that one to stop gating work. Empty where it would then go on; null where no step of
    /// this group waits for that policy.
    /// </summary>
    public IReadOnlyList<string>? StillOwedBeside(Guid policyId) =>
        _steps
            .Select(step => step is
            {
                Type: WorkflowStepType.EvaluatePolicy,
                Status: StepStatus.Waiting,
                Report: EvaluatePolicyReport { Approvals: { } approvals }
            } && approvals.StillAsks(policyId) ? approvals : null)
            .FirstOrDefault(approvals => approvals is not null) is { } waiting
            ? [.. waiting.Owed.Where(owed => owed.PolicyId != policyId && !owed.IsMet).Select(owed => owed.PolicyName)]
            : null;

    /// <summary>
    /// Stops the approvals that <paramref name="policyId"/> asked for being owed, at each policy step of this group that
    /// still waits for them, because the policy no longer gates work. A step that then owes nobody passes, as it would
    /// with its last approval, and the work goes on. Returns whether any step changed.
    /// </summary>
    /// <remarks>
    /// A suspended or archived policy is not evaluated for new work. Work that was already waiting for it would
    /// otherwise wait for people that nothing asks for any more (ADR006). The agreements already given stay recorded.
    /// </remarks>
    /// <param name="because">
    /// Why, read after the policy's name (<see cref="ReleasedPolicy.Because"/>): "was suspended: under review".
    /// </param>
    public bool ReleaseApprovalsOf(Guid policyId, string because, Guid? byId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(because);

        var waiting = _steps
            .Where(step => step is
            {
                Type: WorkflowStepType.EvaluatePolicy,
                Status: StepStatus.Waiting,
                Report: EvaluatePolicyReport { Approvals: { } approvals }
            } && approvals.StillAsks(policyId))
            .Select(step => step.StepKey)
            .ToList();

        foreach (var stepKey in waiting)
        {
            var (_, report, approvals) = RequireWaitingApprovals(stepKey);
            var released = approvals.Releasing(policyId, because);
            var policyName = released.Released![^1].PolicyName;
            var recorded = report with { Approvals = released };

            if (!released.IsMet)
            {
                Work(stepKey, byId, open => open.Wait(released.WaitingOn, recorded));
                continue;
            }

            Work(stepKey, byId, open => open.Complete(recorded));
            RaiseDomainEvent(new StepApprovedDomainEvent(
                Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, stepKey, Subject.Type, Subject.Id,
                released.Approvals.Count, GroupType.ToString(), ReleasedBecause: $"{policyName} {because}"));
        }

        return waiting.Count > 0;
    }

    private (StepExecution Step, EvaluatePolicyReport Report, PolicyApprovals Approvals) RequireWaitingApprovals(string stepKey)
    {
        var step = RequirePolicyStep(stepKey);

        return step is { Status: StepStatus.Waiting, Report: EvaluatePolicyReport { Approvals: { } approvals } report }
            ? (step, report, approvals)
            : throw new OrchestratorDomainException($"Step '{stepKey}' is {step.Status} and is not waiting for approval.");
    }

    private StepExecution RequirePolicyStep(string stepKey)
    {
        var step = RequireStep(stepKey);

        return step.Type == WorkflowStepType.EvaluatePolicy
            ? step
            : throw new OrchestratorDomainException($"Step '{stepKey}' is {Article.Before(step.Type)} step, not a policy step.");
    }

    /// <summary>
    /// Records where a step's transcript is stored once it is sealed. Recording the same seal again changes nothing. It
    /// is accepted in any step status, because sealing is bookkeeping, not the step's work.
    /// </summary>
    public void SealStepTranscript(string stepKey, TranscriptSeal transcript, Guid? byId)
    {
        ArgumentNullException.ThrowIfNull(transcript);

        var step = FindStep(stepKey)
            ?? throw new OrchestratorDomainException($"Group '{GroupKey}' has no step '{stepKey}'.");

        if (step.Seal(transcript))
            Touch(byId);
    }

    /// <summary>Whether retention may remove <paramref name="stepKey"/>'s transcript now (ADR013).</summary>
    public bool IsStepTranscriptDue(string stepKey, TimeSpan keptFor, DateTimeOffset now) =>
        RequireStep(stepKey).IsTranscriptDue(keptFor, now);

    public void RemoveStepTranscript(string stepKey, TranscriptExcerpt excerpt, TimeSpan keptFor, DateTimeOffset now)
    {
        var step = RequireStep(stepKey);
        var bytes = step.Transcript?.Bytes ?? 0;

        if (!step.RemoveTranscript(excerpt, keptFor, now))
            return;

        Touch(null);
        RaiseDomainEvent(new StepTranscriptRemovedDomainEvent(
            Id, WorkflowId, stepKey, step.Type.ToString(), bytes, step.TranscriptRemovalPolicy!));
    }

    /// <param name="report">What the step found, where that is why it failed: a blocking policy's verdicts.</param>
    public void FailStep(string stepKey, string error, Guid? byId, StepReport? report = null) =>
        Move(stepKey, byId, step => step.Fail(error, report));

    /// <summary>Ends a step without its work because it was not needed this time.</summary>
    public void SkipStep(string stepKey, string reason, Guid? byId) =>
        Move(stepKey, byId, step => step.Pass(StepStatus.Skipped, reason));

    /// <summary>Marks a step nothing applied to when reached. It stays, so what would have run is readable.</summary>
    public void MarkStepInactive(string stepKey, string reason, Guid? byId) =>
        Move(stepKey, byId, step => step.Pass(StepStatus.Inactive, reason));

    public void MarkInactive(string reason, Guid? byId)
    {
        if (IsReached)
            throw new OrchestratorDomainException($"Group '{GroupKey}' was reached already, so it is not passed over now.");

        foreach (var step in _steps.Where(step => !step.IsEnded).ToList())
            Move(step.StepKey, byId, open => open.Pass(StepStatus.Inactive, reason));
    }

    public void InterruptStep(string stepKey, DateTimeOffset? retryAt, Guid? byId)
    {
        var step = RequireStep(stepKey);

        if (!step.Interrupt(retryAt))
            return;

        Interruptions++;
        Touch(byId);
        RaiseDomainEvent(new StepExecutionChangedDomainEvent(
            Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, stepKey, step.Type.ToString(), step.Status.ToString(),
            GroupType.ToString(), IsReached));
    }

    // Doing a step's work waits for the group to be reached and for every step it names to have passed; ending it
    // without its work — failed, skipped, inactive, cancelled — does not.
    private void Work(string stepKey, Guid? byId, Func<StepExecution, bool> move)
    {
        var step = RequireStep(stepKey);

        if (!IsReached)
        {
            throw new OrchestratorDomainException(
                $"Group '{GroupKey}' has not been reached: a group before it has not passed, so step '{stepKey}' waits.");
        }

        var waitingFor = step.DependsOn.FirstOrDefault(key => FindStep(key) is not { HasPassed: true });
        if (waitingFor is not null)
            throw new OrchestratorDomainException($"Step '{stepKey}' follows '{waitingFor}', which has not passed.");

        Move(stepKey, byId, move);
    }

    private void Move(string stepKey, Guid? byId, Func<StepExecution, bool> move)
    {
        var step = RequireStep(stepKey);

        if (!move(step))
            return;

        // Waiting for a dependency is said again by the move that waits for one; any other move ends it.
        AwaitsDependency = null;
        Touch(byId);
        RaiseDomainEvent(new StepExecutionChangedDomainEvent(
            Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, stepKey, step.Type.ToString(), step.Status.ToString(),
            GroupType.ToString(), IsReached));

        if (EndedAt is null && IsEnded)
        {
            EndedAt = DateTimeOffset.UtcNow;
            HoldsInstance = false;
            RaiseDomainEvent(new GroupExecutionEndedDomainEvent(
                Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, Status.ToString(), Subject.Type, Subject.Id, InstanceId,
                GroupType.ToString()));

            // An instance step group failing, or a release's destination, is a fact people are told of, so it is kept on the
            // trail (ADR019).
            if ((InstanceId is not null || GroupType == StepGroupType.Destination) && Status == StepStatus.Failed)
            {
                var failed = _steps.First(open => open.Status == StepStatus.Failed);
                RaiseDomainEvent(new GroupExecutionFailedDomainEvent(
                    Id, WorkflowId, WorkflowType.ToString(), Attempt, GroupKey, failed.StepKey, Subject.Type, Subject.Id,
                    failed.Error ?? "It failed.", GroupType.ToString()));
            }
        }
    }

    private StepExecution RequireStep(string stepKey) =>
        FindStep(stepKey)
        ?? throw new OrchestratorDomainException($"Group '{GroupKey}' has no step '{stepKey}'.");
}
