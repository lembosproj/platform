using Lembos.Core.Automation;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Whether the platform can reach a subject from the fleet that would have to: an execution target, a credential's
/// uses, or a blueprint version's artifacts (ADR018).
/// </summary>
/// <remarks>
/// It is laid out from the subject when it is asked for. The worker marks inactive the group of a use removed before
/// the group runs. A use added after that is checked by the next check.
/// </remarks>
public sealed class CheckConnectionWorkflow : Workflow
{
    /// <summary>Group keys, which the worker's check reads to know what each group asks.</summary>
    public static class GroupKeys
    {
        public const string Target = "target";
        public const string Identity = "identity";
        public const string Directory = "directory";
        public const string Candidate = "candidate";
        public const string Version = "version";

        /// <summary>The group for a credential's use on one type of source host.</summary>
        public static string SourceAccess(BlueprintArtifactSourceType sourceType) => $"source-access/{sourceType}";

        /// <summary>The type of source host a source-access group asks; null for any other group.</summary>
        public static BlueprintArtifactSourceType? SourceAccessOf(string groupKey) =>
            groupKey.StartsWith("source-access/", StringComparison.Ordinal)
            && Enum.TryParse<BlueprintArtifactSourceType>(groupKey["source-access/".Length..], out var sourceType)
                ? sourceType
                : null;
    }

    public static class StepKeys
    {
        /// <summary>The one step of a target's or a credential use's group.</summary>
        public const string Probe = "probe";

        /// <summary>A version's own tool's artifact, or a proposed source's.</summary>
        public const string Fetch = "fetch";

        public const string FetchSlot = "fetch-slot";
    }

    // EF Core
    private CheckConnectionWorkflow() { }

    private CheckConnectionWorkflow(EntityRef subject, IReadOnlyList<CheckStepGroup> groups, Guid? createdById)
        : base(WorkflowType.CheckConnection, subject, groups, createdById)
    {
    }

    /// <summary>A target, reached as a tool step would reach it.</summary>
    public static CheckConnectionWorkflow For(ExecutionTarget target, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(target);

        return new CheckConnectionWorkflow(
            target.ToRef(),
            [new CheckStepGroup(GroupKeys.Target, "The target", [new Step(StepKeys.Probe, WorkflowStepType.ProbeTarget, $"Reach {target.Name}")])],
            createdById);
    }

    /// <summary>A credential: who it signs in as, then each source and the directory it is named for.</summary>
    public static CheckConnectionWorkflow For(Credential credential, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(credential);

        List<CheckStepGroup> groups =
        [
            new(GroupKeys.Identity, "Who it signs in as",
                [new Step(StepKeys.Probe, WorkflowStepType.VerifyIdentity, "Ask its issuer")])
        ];

        groups.AddRange(credential.SourceAccess.Select(access => new CheckStepGroup(
            GroupKeys.SourceAccess(access.SourceType),
            $"{access.SourceType} sources",
            [new Step(StepKeys.Probe, WorkflowStepType.ProbeSourceAccess, $"Read {string.Join(", ", access.Hosts)}")])));

        if (credential.Directory is not null)
        {
            groups.Add(new CheckStepGroup(GroupKeys.Directory, "The directory",
                [new Step(StepKeys.Probe, WorkflowStepType.ReadDirectory, "Read the directory")]));
        }

        return new CheckConnectionWorkflow(credential.ToRef(), groups, createdById);
    }

    /// <summary>
    /// A blueprint version: a proposed source first, while one waits, then the version's own artifact and its slot
    /// tool's. Null when there is nothing to fetch yet.
    /// </summary>
    public static CheckConnectionWorkflow? For(BlueprintVersion version, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(version);

        List<CheckStepGroup> groups = [];

        if (version.IsCandidateCheckPending)
        {
            groups.Add(new CheckStepGroup(GroupKeys.Candidate, "The proposed source",
                [new Step(StepKeys.Fetch, WorkflowStepType.FetchArtifact,
                    version.CandidateSource is { } proposed ? $"{FetchLabel.Of(proposed)}, as proposed" : "Fetch the proposed source")]));
        }

        // A source an author proposed is answered first, and the version's own check follows only where one was
        // asked for as well.
        if (version.Tool.Source is not null && (groups.Count == 0 || version.IsCheckPending))
        {
            var slotTool = version.ToolAt(EnvironmentLevel.Slot);

            List<Step> steps = [new(StepKeys.Fetch, WorkflowStepType.FetchArtifact, FetchLabel.Of(version.Tool.Source))];

            if (slotTool is not null)
                steps.Add(new Step(StepKeys.FetchSlot, WorkflowStepType.FetchArtifact, slotTool.Source is { } slotSource
                    ? $"{FetchLabel.Of(slotSource)} for the slot level"
                    : $"Fetch the slot level's {Artifact(slotTool)}"));

            groups.Add(new CheckStepGroup(GroupKeys.Version, "The version's artifacts", steps));
        }

        return groups.Count == 0
            ? null
            : new CheckConnectionWorkflow(EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id), groups, createdById);
    }

    private static string Artifact(BlueprintTool tool) =>
        tool.Type == BlueprintToolType.Helm ? "chart" : "module";

    // ── Asks ──

    /// <summary>When a check of the target was last asked for and has not been answered.</summary>
    public static DateTimeOffset? RequestedAt(ExecutionTarget target) => target.CheckRequestedAt;

    /// <summary>The latest ask of any of the credential's uses: one check answers them all.</summary>
    public static DateTimeOffset? RequestedAt(Credential credential)
    {
        DateTimeOffset?[] asks =
        [
            credential.IdentityCheck.CheckRequestedAt,
            credential.Directory?.CheckRequestedAt,
            .. credential.SourceAccess.Select(access => access.CheckRequestedAt)
        ];

        return asks.Max();
    }

    /// <summary>The latest ask of the version's artifacts or of a proposed source: one check answers both.</summary>
    public static DateTimeOffset? RequestedAt(BlueprintVersion version)
    {
        DateTimeOffset?[] asks = [version.CheckRequestedAt, version.CandidateRequestedAt];
        return asks.Max();
    }

}
