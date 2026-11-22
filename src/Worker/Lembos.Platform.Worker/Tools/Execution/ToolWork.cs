using System.Text.Json.Serialization;
using Lembos.Orchestrator.GraphQL.Client.Internal;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// What a tool's work is done for (ADR012). The work's sessions, and its access to the state that the platform keeps,
/// are issued to it. The work's workspace on this worker is named after it.
/// </summary>
/// <remarks>
/// Abstract, because what the Orchestrator issues them to says who asks. An instance step group asks by one of its
/// steps, only while it runs, and only on the targets that its first step resolved (ADR011). It is polymorphic on the
/// wire, where what a tool works from crosses Temporal as JSON.
/// </remarks>
/// <param name="Id">The group's execution.</param>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "for")]
[JsonDerivedType(typeof(InstanceStepWork), "group")]
public abstract record ToolWork(Guid Id)
{
    /// <summary>
    /// A session on <paramref name="targetId"/> for this work, for as long as a tool activity may run.
    /// </summary>
    internal abstract IssueExecutionTargetSessionInput SessionOn(Guid targetId);

    /// <summary>Access to the state the platform keeps for this work, as long-lived as a session.</summary>
    internal abstract IssueStateAccessInput StateAccess();

    /// <summary>How long what is issued for the work lasts: as long as a tool activity may run.</summary>
    private protected const int LifetimeMinutes = 60;
}

/// <param name="Id">The group's execution.</param>
/// <param name="StepKey">The step the work is done under, which names the group to what is issued for it.</param>
public sealed record InstanceStepWork(Guid Id, string StepKey) : ToolWork(Id)
{
    /// <summary>What a session, a fetch's audit row and a target's answer say they were for.</summary>
    public override string ToString() => $"instance step group {Id}";

    internal override IssueExecutionTargetSessionInput SessionOn(Guid targetId) =>
        new() { Id = targetId, Step = Step, LifetimeMinutes = LifetimeMinutes, Reason = ToString() };

    internal override IssueStateAccessInput StateAccess() => new() { Step = Step, LifetimeMinutes = LifetimeMinutes };

    private WorkflowStepRefInput Step => new() { GroupExecutionId = Id, StepKey = StepKey };
}
