using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Checks;

public static class ConnectionCheckActivityNames
{
    public const string Route = "check-connection-route";
    public const string ProbeTarget = "check-connection-probe-target";
    public const string VerifyIdentity = "check-connection-verify-identity";
    public const string ProbeSourceAccess = "check-connection-probe-source-access";
    public const string ReadDirectory = "check-connection-read-directory";
    public const string FetchProposed = "check-connection-fetch-proposed";
    public const string Fetch = "check-connection-fetch";
    public const string RecordFetches = "check-connection-record-fetches";
}

/// <summary>
/// Reads the attempt a check runs and decides which fleet asks each of its steps. Served on the tool-neutral queue,
/// because reading the attempt and its subject needs no binary and no credential.
/// </summary>
/// <remarks>A fleet is named by its check queue, never its tool queue, so a check never waits for tool steps.</remarks>
internal sealed class ConnectionCheckRouting(IOrchestratorInternalClient orchestrator)
{
    /// <summary>
    /// Any fleet that fetches modules and charts reaches the hosts they live on. Terraform's fleet is the one every
    /// deployment runs.
    /// </summary>
    internal const string CredentialQueue = PlatformWorkflows.ModuleCheckQueue;

    /// <summary>The attempt's steps and where each is asked from; null when the attempt is gone or ended.</summary>
    [Activity(ConnectionCheckActivityNames.Route)]
    public async Task<CheckConnectionContext?> RouteAsync(CheckConnectionRequest request)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        var read = await orchestrator.GetWorkflowAttempt.ExecuteAsync(request.WorkflowId, request.Attempt, ct);
        read.EnsureNoErrors();

        if (read.Data?.WorkflowAttempt is not { } workflow
            || !workflow.Attempts.Any(attempt => attempt.Sequence == request.Attempt && attempt.Status == AttemptStatus.Running))
            return null;

        List<WorkflowStep> steps =
        [
            .. workflow.Executions.SelectMany(execution => execution.Steps.Select(step =>
                new WorkflowStep(request.WorkflowId, request.Attempt, execution.Id, execution.GroupKey, step.StepKey)))
        ];

        var (queue, notChecked, blueprint) = workflow.SubjectType switch
        {
            CheckSubjects.ExecutionTarget => await RouteTargetAsync(workflow.SubjectId, ct),
            CheckSubjects.BlueprintVersion => await RouteVersionAsync(workflow.SubjectId, ct),
            CheckSubjects.Credential => (CredentialQueue, null, null),
            _ => (null, ConnectionCheckReasons.NotCheckable(workflow.SubjectType), null)
        };

        return new CheckConnectionContext(
            workflow.SubjectType, workflow.SubjectId, steps, queue, notChecked, blueprint);
    }

    /// <summary>
    /// The fleet whose tool would use the target: Terraform for a cloud account, Helm for a cluster. It is the pairing
    /// that decides which target the tool work is sent to (ADR011), so a target is checked from where it is reached.
    /// </summary>
    private async Task<(string?, string?, BlueprintCheckContext?)> RouteTargetAsync(Guid id, CancellationToken ct)
    {
        var result = await orchestrator.GetExecutionTargetForToolWork.ExecuteAsync(id, ct);
        result.EnsureNoErrors();

        if (result.Data?.ExecutionTarget is not { } target)
            return (null, ConnectionCheckReasons.TargetGone, null);

        if (target.Status == ExecutionTargetStatus.Decommissioned)
            return (null, ConnectionCheckReasons.TargetDecommissioned, null);

        return (QueueFor(target.Type), null, null);
    }

    internal static string QueueFor(ExecutionTargetType target) =>
        target is ExecutionTargetType.KubernetesCluster
            ? PlatformWorkflows.HelmCheckQueue
            : PlatformWorkflows.ModuleCheckQueue;

    /// <summary>The fleet whose tool runs each level of the version, and a proposed source's level (ADR018).</summary>
    private async Task<(string?, string?, BlueprintCheckContext?)> RouteVersionAsync(
        Guid versionId, CancellationToken ct)
    {
        if (await orchestrator.ReadVersionAsync(versionId, ct) is not var (blueprint, version))
            return (null, ConnectionCheckReasons.VersionGone, null);

        var slot = BlueprintTools.At(version, slot: true) is null ? null : QueueFor(BlueprintTools.TypeAt(version, slot: true));

        // Routed with the coordinate it proposes, which its answer is recorded against: an answer about a source the
        // author has replaced since is recognised and dropped rather than recorded against the new one.
        var candidate = version.Candidate is { RequestedAt: not null } proposed
            ? Proposed(proposed.Source, versionId, proposed.Level)
            : null;

        return (
            QueueFor(BlueprintTools.TypeAt(version, slot: false)),
            null,
            new BlueprintCheckContext(
                blueprint.Id,
                slot,
                candidate,
                candidate is null ? null : QueueFor(BlueprintTools.TypeAt(version, candidate.SlotLevel))));
    }

    private static ArtifactCoordinate Proposed(IArtifactSource source, Guid versionId, string? level) =>
        BlueprintTools.Coordinate(source, versionId, slotLevel: BlueprintTools.IsSlot(level)) with { Candidate = true };

    internal static string QueueFor(BlueprintToolType tool) =>
        tool == BlueprintToolType.Helm
            ? PlatformWorkflows.HelmCheckQueue
            : PlatformWorkflows.ModuleCheckQueue;
}
