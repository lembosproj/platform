using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.SeedWork;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Reads workflows in the shape a page shows them (ADR012). It reads what each group and step did, and what the server
/// works out from it: a title, who started the work, what it plans to change, what it waits on, the graph to draw, and
/// what the person reading may do.
/// </summary>
/// <remarks>
/// <b>The server works these out, never the page.</b> A page draws these and decides none of them, so the Portal and a
/// future CLI say the same thing about the same work.
/// </remarks>
public sealed class WorkflowDetailReader(
    IGroupExecutionReader executions,
    IEnvironmentReader environments,
    IComponentReader components,
    IResourceReader resources,
    IInstanceSpecReader specs,
    ReleaseHoldCheck holds,
    ApproverCheck approvers,
    IExecutionTargetReader targets,
    ICredentialReader credentials,
    IBlueprintReader blueprints,
    IArtifactReader artifacts,
    IUserReadStore users,
    ICurrentPrincipal principal)
{
    /// <summary>A stage box's key prefix. An environment box's prefix is <see cref="EnvironmentBox"/>.</summary>
    private const string StageBox = "stage-";

    private const string EnvironmentBox = "environment-";

    /// <summary>The key of the node every graph starts from.</summary>
    public const string StartNode = "start";

    private readonly Dictionary<Guid, DeliveryEnvironment?> _environments = [];

    private readonly Dictionary<Guid, ActorDto?> _people = [];

    /// <summary>
    /// One attempt of <paramref name="workflow"/> — the one asked for, or else the latest — read whole. Null where that
    /// attempt does not exist.
    /// </summary>
    public async ValueTask<WorkflowDto?> ReadAsync(Workflow workflow, int? attempt, CancellationToken ct)
    {
        var sequence = attempt ?? workflow.LatestAttempt?.Sequence;

        if (sequence is not { } shown || workflow.FindAttempt(shown) is null)
            return null;

        var ran = await executions.ListForAttemptAsync(workflow.Id, shown, ct);
        var read = WorkflowMapping.ToDto(workflow, shown, ran);
        var acted = await WithActsAsync(workflow, ran, read.Executions, ct);
        var canRetry = await CanRetryAsync(workflow, ct);

        return read with
        {
            Executions = await WithDependenciesAsync(ran, acted, ct),
            Title = await TitleAsync(workflow, ct),
            StartedBy = await StarterOfAsync(workflow, ct),
            EndedAt = workflow.LatestAttempt?.EndedAt,
            Changes = ChangeCountsDto.From(ChangeCounts.Of(ran.SelectMany(execution => execution.Steps))),
            WaitingOn = WaitingOn(workflow, ran),
            Graph = await GraphAsync(workflow, ct),
            VersionTag = await VersionTagAsync(workflow, ct),
            CanRetry = canRetry,
            NextSteps = canRetry && shown == workflow.LatestAttempt?.Sequence && workflow is InstanceWorkflow atInstances
                ? await NextStepsAsync(atInstances, ran, ct)
                : [],
            CanAbandon = workflow is ReleaseWorkflow { WalksPath: true, ReachedProductionAt: null, AbandonedAt: null }
                         && workflow.LatestAttempt is { IsRunning: true },
            Answer = AnswerOf(workflow, shown, ran),
            Abandoned = await AbandonmentOfAsync(workflow, ct)
        };
    }

    /// <summary><paramref name="workflow"/> as a list of work shows it, at its latest attempt.</summary>
    public async ValueTask<WorkflowSummaryDto?> SummarizeAsync(Workflow workflow, CancellationToken ct)
    {
        if (workflow.LatestAttempt is not { } latest)
            return null;

        var ran = await executions.ListForAttemptAsync(workflow.Id, latest.Sequence, ct);

        return new WorkflowSummaryDto(
            workflow.Id,
            workflow.Type,
            await TitleAsync(workflow, ct),
            workflow.Subject.Type,
            workflow.Subject.Id,
            latest.Status,
            latest.Sequence,
            workflow.CreatedAt,
            latest.EndedAt,
            await StarterOfAsync(workflow, ct),
            ChangeCountsDto.From(ChangeCounts.Of(ran.SelectMany(execution => execution.Steps))),
            WaitingOn(workflow, ran),
            VersionOf(workflow),
            await VersionTagAsync(workflow, ct),
            await CanRetryAsync(workflow, ct),
            FailureOf(workflow, ran),
            SlotsOf(workflow),
            (workflow as DrainWorkflow)?.KeepsSlot,
            AnswerOf(workflow, latest.Sequence, ran),
            await AbandonmentOfAsync(workflow, ct));
    }

    /// <summary><paramref name="read"/>, with the name of the dependency each waiting destination waits for.</summary>
    private async ValueTask<IReadOnlyList<GroupExecutionDto>> WithDependenciesAsync(
        IReadOnlyList<GroupExecution> ran, IReadOnlyList<GroupExecutionDto> read, CancellationToken ct)
    {
        if (!ran.Any(execution => execution.AwaitsDependency is not null))
            return read;

        List<GroupExecutionDto> named = [];

        foreach (var execution in read)
        {
            named.Add(ran.First(each => each.Id == execution.Id).AwaitsDependency is { } dependency
                      && await WorkloadNameAsync(dependency, ct) is { } name
                ? execution with { AwaitsDependency = new AwaitedDependencyDto(dependency.Type, dependency.Id, name) }
                : execution);
        }

        return named;
    }

    /// <summary>Who abandoned a release, when and why. Null for any other work, and while nobody has.</summary>
    private async ValueTask<AbandonmentDto?> AbandonmentOfAsync(Workflow workflow, CancellationToken ct) =>
        workflow is ReleaseWorkflow { AbandonedAt: { } at, AbandonReason: { } reason } release
            ? new AbandonmentDto(at, await PersonAsync(release.AbandonedById, ct), reason)
            : null;

    // ── What a check or a reading found ──

    /// <summary>
    /// What a check, a reading or a drift check found in <paramref name="attempt"/>, once that attempt has ended. It
    /// comes from each step's answer, in the order the groups are laid out. When all is well, it is the one word the
    /// answers share ("Reachable", "Available", "No drift"), or else "Passed". Otherwise it is the first answer that is
    /// not well, with the part it came from where there are several parts.
    /// </summary>
    private static WorkflowCheckReportDto? AnswerOf(Workflow workflow, int attempt, IReadOnlyList<GroupExecution> ran)
    {
        if (workflow is not (CheckConnectionWorkflow or InspectWorkflow or DriftCheckWorkflow)
            || workflow.FindAttempt(attempt) is not { IsRunning: false })
        {
            return null;
        }

        // Drift found is the check's answer, never a failure of it: the check did its work (ADR005).
        if (workflow is DriftCheckWorkflow)
        {
            var drift = ran.SelectMany(execution => execution.Steps).Select(step => step.Report).OfType<DriftReport>().FirstOrDefault();

            return drift switch
            {
                null => null,
                { FoundDrift: false } => new WorkflowCheckReportDto(true, "No drift"),
                _ => new WorkflowCheckReportDto(false, $"Drifted ({drift.Count})", Drifted: true)
            };
        }

        List<(string Part, bool Passed, string Text)> found = [];

        foreach (var group in workflow.Groups.OrderBy(group => group.Order))
        {
            foreach (var step in ran.FirstOrDefault(execution => execution.GroupKey == group.Key)?.Steps ?? [])
            {
                (bool Passed, string Text)? answer = step.Report switch
                {
                    ProbeTargetReport probe => Verified(probe.Status),
                    VerifyIdentityReport { Status: VerificationStatus.Reachable, AuthenticatedAs: { Length: > 0 } who } =>
                        (true, $"Signs in as {who}"),
                    VerifyIdentityReport identity => Verified(identity.Status),
                    ProbeSourceAccessReport access => Verified(access.Status),
                    ReadDirectoryReport directory => Verified(directory.Status),
                    FetchArtifactReport fetch => (fetch.Availability == BlueprintVersionAvailability.Available, Words(fetch.Availability)),
                    ReadInterfaceReport { State: SourceInterfaceState.Read } read =>
                        (true, $"Read: {Count(read.Inputs, "input")}, {Count(read.Outputs, "output")}"),
                    ReadInterfaceReport read => (false, Words(read.State)),
                    ImportInterfaceReport { Imported: true } => (true, "Imported"),
                    _ => null
                };

                if (answer is { } said)
                    found.Add((group.Label, said.Passed, said.Text));
            }
        }

        if (found.Count == 0)
            return null;

        if (found.FirstOrDefault(each => !each.Passed) is { Text: not null } failed)
        {
            var parts = found.Select(each => each.Part).Distinct(StringComparer.Ordinal).Count();
            return new WorkflowCheckReportDto(false, parts > 1 ? $"{failed.Text}: {failed.Part}" : failed.Text);
        }

        // A reading says what it read, and whether it was imported; a check the word its parts share.
        if (workflow is InspectWorkflow)
        {
            var read = found.LastOrDefault(each => each.Text.StartsWith("Read:", StringComparison.Ordinal)).Text ?? found[^1].Text;
            return new WorkflowCheckReportDto(true, found.Any(each => each.Text == "Imported") ? $"{read}, imported" : read);
        }

        return new WorkflowCheckReportDto(true, found.Select(each => each.Text).Distinct(StringComparer.Ordinal).Count() == 1
            ? found[0].Text
            : "Passed");

        static (bool, string) Verified(VerificationStatus status) => (status == VerificationStatus.Reachable, Words(status));
    }

    /// <summary>A closed set's value written as words for a reader: "NotFound" becomes "Not found".</summary>
    private static string Words<TValue>(TValue value) where TValue : struct, Enum
    {
        var name = value.ToString();
        var words = new System.Text.StringBuilder(name.Length + 4);

        for (var at = 0; at < name.Length; at++)
        {
            if (at > 0 && char.IsUpper(name[at]))
                words.Append(' ').Append(char.ToLowerInvariant(name[at]));
            else
                words.Append(name[at]);
        }

        return words.ToString();
    }

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

    /// <summary>The first step that failed, in the order the groups are laid out.</summary>
    private static FailedStepDto? FailureOf(Workflow workflow, IReadOnlyList<GroupExecution> ran)
    {
        foreach (var group in workflow.Groups.OrderBy(group => group.Order))
        {
            var failed = ran.FirstOrDefault(execution => execution.GroupKey == group.Key)?.Steps
                .FirstOrDefault(step => step.Status == StepStatus.Failed);

            if (failed is not null)
                return new FailedStepDto(group.Key, failed.StepKey, group.FindStep(failed.StepKey)?.Label ?? failed.StepKey, failed.Error);
        }

        return null;
    }

    /// <summary>The slots a workflow works in, in the order its groups are laid out.</summary>
    private static IReadOnlyList<string> SlotsOf(Workflow workflow) =>
    [
        .. workflow.Groups
            .OrderBy(group => group.Order)
            .Select(group => group switch
            {
                InstanceStepGroup { Level: not InstanceType.Foundation } instance => instance.SlotName,
                DrainStepGroup drain => drain.SlotName,
                _ => null
            })
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
    ];

    /// <summary>
    /// The environment version <paramref name="workflow"/> builds or previews. Null for any other work.
    /// </summary>
    public static Guid? VersionOf(Workflow workflow) => workflow switch
    {
        ProvisionWorkflow { BuildsVersion: { } built } => built.Id,
        DraftVersionPreviewWorkflow preview => preview.DraftVersionRef.Id,
        _ => null
    };

    /// <summary>Who started the work: whoever asked for its first attempt, or published what made it.</summary>
    private ValueTask<ActorDto?> StarterOfAsync(Workflow workflow, CancellationToken ct) =>
        PersonAsync(workflow.Attempts.OrderBy(attempt => attempt.Sequence).FirstOrDefault()?.CreatedById, ct);

    /// <summary>
    /// A person by id. Each person is read once per page, however many times the work names them. Null for nobody, and
    /// for a service.
    /// </summary>
    private async ValueTask<ActorDto?> PersonAsync(Guid? personId, CancellationToken ct)
    {
        if (personId is not { } id)
            return null;

        if (!_people.TryGetValue(id, out var person))
        {
            _people[id] = person = await users.GetByIdAsync(id, ct) is { } user
                ? new ActorDto(user.Id, user.Name, ActorType.User)
                : null;
        }

        return person;
    }

    // ── What the person reading may do ──

    private async ValueTask<IReadOnlyList<GroupExecutionDto>> WithActsAsync(
        Workflow workflow,
        IReadOnlyList<GroupExecution> ran,
        IReadOnlyList<GroupExecutionDto> read,
        CancellationToken ct)
    {
        if (principal.PrincipalId is not { } viewer || !ran.Any(execution => execution.Steps.Any(AsksApproval)))
            return read;

        var held = principal.Permissions.Select(permission => permission.ToString()).ToList();
        List<GroupExecutionDto> acted = [];

        foreach (var execution in read)
        {
            var asking = ran.First(each => each.Id == execution.Id);

            if (!asking.Steps.Any(AsksApproval))
            {
                acted.Add(execution);
                continue;
            }

            var group = workflow.FindGroup(execution.GroupKey);

            // The approving commands ask for the approve permission, a plan's and a release's alike (ADR006).
            var permitted = held.Contains(PermissionNames.AutomationWorkflowsApprove, StringComparer.Ordinal);
            var mayAct = permitted && group is not null;
            var hold = mayAct ? await HoldAsync(workflow, group, ct) : null;
            var standing = mayAct ? await approvers.StandingOfAsync(workflow, group!, viewer, ct) : OwnerStanding.Outside;
            var requestedById = workflow.FindAttempt(asking.Attempt)?.CreatedById;

            // Said in the order the approve command refuses: the permission, then a hold, then the step's own reasons.
            string? WhyNot(string stepKey, Guid policyId) =>
                !permitted ? $"Approving takes the {PermissionNames.AutomationWorkflowsApprove} permission, which you do not hold."
                : group is null ? $"Group '{execution.GroupKey}' is not part of its workflow, so nobody acts on it."
                : hold ?? asking.ApprovalRefusalFor(stepKey, policyId, viewer, standing, requestedById);

            acted.Add(execution with
            {
                Steps =
                [
                    .. execution.Steps.Select(step => step is
                        {
                            Status: StepStatus.Waiting,
                            Report: EvaluatePolicyReportDto { Approvals: { } approvals } report
                        }
                        ? WithRowActs(step, report, approvals, row => (
                            WhyNot(step.StepKey, row.PolicyId),
                            mayAct && asking.CanBeRejectedBy(step.StepKey, row.PolicyId, viewer, standing, requestedById)))
                        : step)
                ]
            });
        }

        return acted;
    }

    /// <summary>
    /// A policy step with what the person reading may do on each policy's row. The step itself says what they may do on
    /// at least one of its rows.
    /// </summary>
    private static StepExecutionDto WithRowActs(
        StepExecutionDto step,
        EvaluatePolicyReportDto report,
        PolicyApprovalsDto approvals,
        Func<ApprovalOwedDto, (string? CannotApproveBecause, bool CanReject)> acts)
    {
        var rows = approvals.Owed
            .Select(row => acts(row) is var (cannotApproveBecause, canReject)
                ? row with
                {
                    CanApprove = cannotApproveBecause is null,
                    CanReject = canReject,
                    CannotApproveBecause = cannotApproveBecause
                }
                : row)
            .ToList();

        return step with
        {
            Report = report with { Approvals = approvals with { Owed = rows } },
            CanApprove = rows.Any(row => row.CanApprove),
            CanReject = rows.Any(row => row.CanReject)
        };
    }

    /// <summary>A policy step that waits for the people its verdicts ask to approve.</summary>
    private static bool AsksApproval(StepExecution step) =>
        step is { Status: StepStatus.Waiting, Report: EvaluatePolicyReport { Approvals: not null } };

    /// <summary>
    /// The freeze or the suspension that holds the release <paramref name="group"/> belongs to, worded as the approve
    /// command words it. The approve command refuses while the release is held (ADR015). Null where nothing holds it.
    /// </summary>
    private async ValueTask<string?> HoldAsync(Workflow workflow, StepGroup? group, CancellationToken ct) =>
        workflow is ReleaseWorkflow { WalksPath: true } && EnvironmentOf(group) is { } environmentId
            ? await holds.WhyAsync([workflow.Subject.Id], environmentId, ct)
            : null;

    /// <summary>
    /// What to do about each resource the attempt found standing outside its tool's state, by the rule a retry refuses
    /// by, so the page never offers a choice the retry would refuse.
    /// </summary>
    private async ValueTask<IReadOnlyList<NextStepDto>> NextStepsAsync(
        InstanceWorkflow workflow, IReadOnlyList<GroupExecution> ran, CancellationToken ct)
    {
        var byGroup = ran.ToDictionary(execution => execution.GroupKey, StringComparer.Ordinal);

        return [.. (await ResourcesOutsideState.OfAsync(workflow, byGroup, executions, ct))
            .Select(found => new NextStepDto(found.GroupKey, found.Address, found.ExistingId, found.Choice, found.WhyNot))];
    }

    private async ValueTask<bool> CanRetryAsync(Workflow workflow, CancellationToken ct)
    {
        if (workflow is not InstanceWorkflow
            || workflow.RetryRefusal() is not null
            || workflow.LatestAttempt?.Status is not (AttemptStatus.Failed or AttemptStatus.Rejected or AttemptStatus.Cancelled))
        {
            return false;
        }

        // A version's provision is retried only while its version is in force; a later one is built by its own.
        return workflow is not ProvisionWorkflow { BuildsVersion: { } built }
               || (await EnvironmentAsync(workflow.Subject.Id, ct))?.EffectiveVersion?.Id == built.Id;
    }

    // ── What it waits on ──

    private static WaitingStepDto? WaitingOn(Workflow workflow, IReadOnlyList<GroupExecution> ran)
    {
        foreach (var group in workflow.Groups.OrderBy(group => group.Order))
        {
            var waiting = ran.FirstOrDefault(execution => execution.GroupKey == group.Key)?.Steps
                .FirstOrDefault(step => step.Status == StepStatus.Waiting);

            if (waiting is not null)
                return new WaitingStepDto(group.Key, waiting.StepKey, waiting.Type, waiting.Reason, WorkflowMapping.ToDto(waiting.Report));
        }

        return null;
    }

    private static Guid? EnvironmentOf(StepGroup? group) => group switch
    {
        InstanceStepGroup instance => instance.EnvironmentRef.Id,
        DestinationStepGroup destination => destination.EnvironmentRef.Id,
        _ => null
    };

    // ── What it is called ──

    private async ValueTask<string> TitleAsync(Workflow workflow, CancellationToken ct) => workflow switch
    {
        ProvisionWorkflow { BuildsVersion: not null } => $"Apply {await VersionTagAsync(workflow, ct)}",
        ProvisionWorkflow recreate when workflow.Subject.Type == DeliveryEntityTypes.Environment => RecreateTitle(recreate),
        ProvisionWorkflow => $"Apply {await VersionTagAsync(workflow, ct)}",
        DraftVersionPreviewWorkflow => $"Preview of {await VersionTagAsync(workflow, ct)}",
        ReleaseWorkflow { WalksPath: true } release => await ReleaseTitleAsync(release, ct),
        ReleaseWorkflow rollback => $"Roll back {await PlacementOfAsync(rollback, ct)}",
        TeardownWorkflow when workflow.Subject.Type == DeliveryEntityTypes.Environment =>
            $"Tear down {await EnvironmentNameAsync(workflow.Subject.Id, ct)}",
        TeardownWorkflow teardown => $"Tear down {await PlacementOfAsync(teardown, ct)}",
        DriftCheckWorkflow check =>
            $"Check {await EnvironmentNameAsync(check.Check.EnvironmentRef.Id, ct)}/{check.Check.SlotName} for drift",
        DrainWorkflow drain => $"Drain {drain.Drain.SlotName}",
        CheckConnectionWorkflow { Subject.Type: InfrastructureEntityTypes.ExecutionTarget } =>
            $"Check {(await targets.GetAsync(workflow.Subject.Id, ct))?.Name.ToString() ?? "a target"}",
        CheckConnectionWorkflow { Subject.Type: InfrastructureEntityTypes.Credential } =>
            $"Check {(await credentials.GetAsync(workflow.Subject.Id, ct))?.Name.ToString() ?? "a credential"}",
        CheckConnectionWorkflow => $"Check {await VersionTagAsync(workflow, ct) ?? "a version"}",
        InspectWorkflow inspect =>
            $"Read the {(inspect is InspectChartWorkflow ? "chart" : "module")} of {await VersionTagAsync(workflow, ct) ?? "a version"}"
            + (inspect.Level == EnvironmentLevel.Slot ? " at the slot level" : null),
        _ => workflow.Type.ToString()
    };

    /// <summary>
    /// The tag of the version the work builds, previews, releases or checks: the environment version a provision builds
    /// or a preview previews, the spec version a release or an apply carries, or the blueprint version a connection
    /// check or a reading is about. Null for work with no version, such as a drain or a slot's Recreate.
    /// </summary>
    private async ValueTask<string?> VersionTagAsync(Workflow workflow, CancellationToken ct) => workflow switch
    {
        ProvisionWorkflow { BuildsVersion: { } built } => await EnvironmentVersionTagAsync(workflow.Subject.Id, built.Id, ct),
        ProvisionWorkflow when workflow.Subject.Type == DeliveryEntityTypes.Environment => null,
        DraftVersionPreviewWorkflow preview => await EnvironmentVersionTagAsync(workflow.Subject.Id, preview.DraftVersionRef.Id, ct),
        ReleaseWorkflow { SpecVersionRef: { } spec } => await SpecVersionTagAsync(spec.Id, ct),
        ProvisionWorkflow or ReleaseWorkflow =>
            ((InstanceWorkflow)workflow).InstanceStepGroups.Select(group => group.SpecVersionRef).FirstOrDefault(found => found is not null) is { } spec
                ? await SpecVersionTagAsync(spec.Id, ct)
                : null,
        CheckConnectionWorkflow { Subject.Type: InfrastructureEntityTypes.BlueprintVersion } =>
            (await blueprints.GetVersionByIdAsync(workflow.Subject.Id, ct))?.VersionTag,
        InspectWorkflow inspect => (await blueprints.GetVersionByIdAsync(inspect.BlueprintVersionId, ct))?.VersionTag,
        _ => null
    };

    /// <summary>
    /// The title of a release along a path, as its subject's page shows it. A resource's release is titled by the spec
    /// version it carries ("Release 1.0.0"). A component's release is titled by the build it ships and the spec version
    /// it ships with ("Release 1.1.0 with spec 1.0.0"). Last comes the release's revision, where the same version was
    /// released before ("Release 1.1.0 with spec 1.0.1 (r2)"). The subject's page already shows the subject's name. The
    /// release's whole name stays its identifier.
    /// </summary>
    /// <remarks>
    /// A component's build is usually released again with a new spec version, so the build alone would give two
    /// different releases the same title.
    /// </remarks>
    private async ValueTask<string> ReleaseTitleAsync(ReleaseWorkflow release, CancellationToken ct)
    {
        var spec = await VersionTagAsync(release, ct);
        var build = release.ArtifactRef is { } artifactRef && await artifacts.GetAsync(artifactRef.Id, ct) is { } artifact
            ? ReleaseNameResolver.VersionOf(artifact.Tag, artifact.Digest)
            : null;

        if ((build ?? spec) is not { } version)
            return release.Name ?? "Release";

        var revision = release.Name is { } name
                       && System.Text.RegularExpressions.Regex.Match(name, @"-r(\d+)$") is { Success: true } matched
                       && int.TryParse(matched.Groups[1].Value, out var number)
            ? number
            : 1;

        var shipped = build is not null && spec is not null ? $"{version} with spec {spec}" : version;
        return revision > 1 ? $"Release {shipped} (r{revision})" : $"Release {shipped}";
    }

    /// <summary>
    /// A provision of an environment that builds no published version: a person building again what a teardown took.
    /// One that builds the foundation is a Rebuild, since a slot does not stand without it; one that builds slots on a
    /// standing foundation is their Recreate.
    /// </summary>
    private static string RecreateTitle(InstanceWorkflow workflow)
    {
        var slots = workflow.InstanceStepGroups
            .Where(group => group.Level == InstanceType.Slot)
            .Select(group => group.SlotName)
            .ToList();

        return workflow.InstanceStepGroups.Any(group => group.Level == InstanceType.Foundation)
            ? slots.Count > 0 ? $"Rebuild the foundation and {string.Join(", ", slots)}" : "Rebuild the foundation"
            : $"Recreate {string.Join(", ", slots)}";
    }

    /// <summary>
    /// The placement that a workload's work at one slot acts on, named as its page names it: "ordering/orders-db in
    /// northwind/prod/eu-west". The name is whole because an environment's Activity shows the same title as the
    /// subject's.
    /// </summary>
    private async ValueTask<string> PlacementOfAsync(InstanceWorkflow workflow, CancellationToken ct)
    {
        var subject = await WorkloadNameAsync(workflow.Subject, ct) ?? "a placement";

        return workflow.InstanceStepGroups.FirstOrDefault() is { } group
            ? $"{subject} in {await EnvironmentNameAsync(group.EnvironmentRef.Id, ct)}/{group.SlotName}"
            : subject;
    }

    /// <summary>
    /// A component's or a resource's qualified name. Null for anything else, and for one no longer kept.
    /// </summary>
    private async ValueTask<string?> WorkloadNameAsync(EntityRef workload, CancellationToken ct) => workload.Type switch
    {
        CatalogEntityTypes.Component => (await components.GetAsync(workload.Id, ct))?.Name.ToString(),
        CatalogEntityTypes.Resource => (await resources.GetAsync(workload.Id, ct))?.Name.ToString(),
        _ => null
    };

    private async ValueTask<string> EnvironmentVersionTagAsync(Guid environmentId, Guid versionId, CancellationToken ct) =>
        (await EnvironmentAsync(environmentId, ct))?.FindVersion(versionId)?.VersionTag ?? "a version no longer kept";

    private async ValueTask<string> SpecVersionTagAsync(Guid specVersionId, CancellationToken ct) =>
        await specs.GetVersionByIdAsync(specVersionId, ct) is { } version ? version.VersionTag : "no longer kept";

    private async ValueTask<string> EnvironmentNameAsync(Guid id, CancellationToken ct) =>
        (await EnvironmentAsync(id, ct))?.Name.ToString() ?? "an environment no longer kept";

    private async ValueTask<DeliveryEnvironment?> EnvironmentAsync(Guid id, CancellationToken ct)
    {
        if (!_environments.TryGetValue(id, out var environment))
            _environments[id] = environment = await environments.GetAsync(id, ct);

        return environment;
    }

    // ── The graph to draw ──

    /// <summary>
    /// The graph of the work: a start node, a node per group under a short name, an edge where a group waits for
    /// another, and a box per stage that holds a box per environment. For a release along a path, each environment box
    /// holds the environment's entry gate, its groups and its exit gate. For other work at instances, the box is the
    /// environment its groups work in, and it holds the work's gate only where the work has one environment only.
    /// </summary>
    private async ValueTask<WorkflowGraphDto> GraphAsync(Workflow workflow, CancellationToken ct)
    {
        var boxes = new List<WorkflowGraphBoxDto>();
        var boxOf = new Dictionary<Guid, string>();

        async ValueTask BoxAsync(Guid environmentId, string? caption)
        {
            var environment = await EnvironmentAsync(environmentId, ct);
            var stage = StageBox + (environment?.Stage.Value ?? "unknown");
            var key = EnvironmentBox + environmentId.ToString("N");

            if (boxes.All(box => box.Key != stage))
                boxes.Add(new WorkflowGraphBoxDto(stage, environment?.Stage.Value ?? "unknown", null, null));

            if (boxes.All(box => box.Key != key))
                boxes.Add(new WorkflowGraphBoxDto(key, environment?.Name.ToString() ?? environmentId.ToString()[..8], caption, stage));

            boxOf[environmentId] = key;
        }

        if (workflow is ReleaseWorkflow { WalksPath: true } release)
        {
            foreach (var entry in release.EntryGates)
                await BoxAsync(entry.EnvironmentRef.Id, entry.Leaves ? "leaving" : null);
        }
        else
        {
            foreach (var environmentId in WorkedIn(workflow))
                await BoxAsync(environmentId, null);
        }

        // Work in one environment only: its gate is that environment's door, drawn in its box.
        var only = workflow is not ReleaseWorkflow { WalksPath: true } && boxOf.Count == 1 ? boxOf.Values.Single() : null;

        List<WorkflowGraphNodeDto> nodes = [new(StartNode, "Start", null, null)];
        List<WorkflowGraphEdgeDto> edges = [];

        foreach (var group in workflow.Groups.OrderBy(group => group.Order))
        {
            var box = (EnvironmentOf(group) ?? EnvironmentOfSubject(workflow)) is { } environmentId
                ? boxOf.GetValueOrDefault(environmentId)
                : null;
            box ??= group is GateStepGroup ? only : null;
            nodes.Add(new WorkflowGraphNodeDto(group.Key, NodeLabelOf(group), group.Key, box));

            if (group.DependsOn.Count == 0)
                edges.Add(new WorkflowGraphEdgeDto(StartNode, group.Key));
            else
                edges.AddRange(group.DependsOn.Select(before => new WorkflowGraphEdgeDto(before, group.Key)));
        }

        return new WorkflowGraphDto(nodes, edges, boxes);
    }

    /// <summary>
    /// The environments a workflow's groups work in, in the order they are laid out. An environment's own work is in
    /// that environment. A resource's work is in each environment the resource places in.
    /// </summary>
    private static IEnumerable<Guid> WorkedIn(Workflow workflow) =>
        EnvironmentOfSubject(workflow) is { } subject
            ? [subject]
            : workflow.Groups.OrderBy(group => group.Order).Select(EnvironmentOf).OfType<Guid>().Distinct();

    /// <summary>
    /// The environment a workflow is about, where it is about one: its provision, preview, drain or teardown.
    /// </summary>
    private static Guid? EnvironmentOfSubject(Workflow workflow) =>
        workflow.Subject.Type == DeliveryEntityTypes.Environment ? workflow.Subject.Id : null;

    /// <summary>
    /// A group's name where its box already says where it is: a gate by what it does, a level by the slot it builds.
    /// </summary>
    private static string NodeLabelOf(StepGroup group) => group switch
    {
        DestinationStepGroup { Exits: true } => "Exit",
        DestinationStepGroup => "Entry",
        GateStepGroup => "Gate",
        TeardownStepGroup { Level: InstanceType.Foundation } => "Tear down the foundation",
        TeardownStepGroup teardown => $"Tear down {teardown.SlotName}",
        InstanceStepGroup { Level: InstanceType.Foundation } => "Foundation",
        InstanceStepGroup instance => instance.SlotName,
        DrainStepGroup drain => $"Empty {drain.SlotName}",
        _ => group.Label
    };
}
