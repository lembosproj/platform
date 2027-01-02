using System.Security.Cryptography;
using System.Text;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>What one finished step found, in a record per <see cref="WorkflowStepType"/> (ADR012).</summary>
/// <remarks>A check's subject keeps its latest answer (ADR018); the step keeps what this attempt found.</remarks>
public abstract record StepReport : PolymorphicValueObject<WorkflowStepType>
{
    /// <summary>
    /// The empty report for a step type that only reports that it finished; null for a type whose report has content.
    /// </summary>
    public static StepReport? EmptyFor(WorkflowStepType type) => type switch
    {
        WorkflowStepType.Init => new InitReport(),
        WorkflowStepType.Render => new RenderReport(),
        WorkflowStepType.Apply => new ApplyReport(),
        WorkflowStepType.Upgrade => new UpgradeReport(),
        WorkflowStepType.Destroy => new DestroyReport(),
        WorkflowStepType.Uninstall => new UninstallReport(),
        _ => null
    };

    /// <summary>The fingerprint of what an apply would change, from a planning step; null for other reports.</summary>
    public virtual string? PlannedChanges => null;
}

/// <summary>What a session against an execution target answered.</summary>
public sealed record ProbeTargetReport(VerificationStatus Status, string? Message) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ProbeTarget;
}

/// <summary>Who a credential's issuer said it signs in as.</summary>
public sealed record VerifyIdentityReport(VerificationStatus Status, string? Message, string? AuthenticatedAs) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.VerifyIdentity;
}

/// <summary>Whether the hosts a credential is named for answered a fetch.</summary>
public sealed record ProbeSourceAccessReport(VerificationStatus Status, string? Message) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ProbeSourceAccess;
}

/// <summary>Whether the directory a credential is named for answered a read.</summary>
public sealed record ReadDirectoryReport(VerificationStatus Status, string? Message) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ReadDirectory;
}

/// <summary>Whether an artifact was found, and the digest it resolved to.</summary>
public sealed record FetchArtifactReport(BlueprintVersionAvailability Availability, string? Message, string? Digest) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.FetchArtifact;
}

/// <summary>What a module or chart declares, counted, or why it could not be read, with no counts.</summary>
public sealed record ReadInterfaceReport(
    SourceInterfaceState State,
    string? Message,
    int Inputs = 0,
    int Outputs = 0,
    int Providers = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ReadInterface;
}

/// <summary>How many of a reading's batches are stored, of how many it was sent in.</summary>
public sealed record RecordInterfaceReport(int Recorded, int Batches) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.RecordInterface;
}

/// <summary>What an import changed on the draft, or why it changed nothing.</summary>
/// <param name="Imported">False when the reading could not be used, or the draft refused it.</param>
public sealed record ImportInterfaceReport(bool Imported, string Message) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ImportInterface;
}

/// <summary>
/// The configuration the group's first step worked out when the group started: the target the tool runs against, the
/// tool's state and providers, or its release and namespace, and the values the module is called with.
/// </summary>
/// <param name="ExecutionTargetRef">Null for a module with no provider target, whose state the platform stores.</param>
/// <param name="Inputs">The module's inputs; null in a report written before they were kept.</param>
/// <remarks>
/// Both halves of the group call the module with these values, so an apply plans against what was approved. No secret
/// value is among them: a secret is kept as its reference, and an output that its tool marked sensitive is left out of
/// what a reference reads (ADR014).
/// </remarks>
public sealed record ResolveConfigurationReport(
    EntityRef? ExecutionTargetRef,
    ToolContext ToolContext,
    ResolvedInputs? Inputs = null)
    : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ResolveConfiguration;

    /// <summary>Whether the tool uses <paramref name="targetRef"/> as its own target or a provider's.</summary>
    public bool UsesTarget(EntityRef targetRef) =>
        ExecutionTargetRef == targetRef
        || (ToolContext as ModuleContext)?.Providers.Any(provider => provider.TargetRef == targetRef) == true;
}

/// <summary>What a module is called with, as a group's first step worked it out.</summary>
/// <param name="ValuesJson">The module's inputs as one JSON object, by name.</param>
/// <param name="OutputNames">The outputs the module publishes here, which a Terraform root exports again.</param>
/// <param name="Unresolved">References that named something not there yet; their inputs are left out.</param>
public sealed record ResolvedInputs(string ValuesJson, IReadOnlyList<string> OutputNames, IReadOnlyList<string> Unresolved)
{
    /// <summary>Compared by value, so a report delivered twice is the same report.</summary>
    public bool Equals(ResolvedInputs? other) =>
        other is not null
        && ValuesJson == other.ValuesJson
        && OutputNames.SequenceEqual(other.OutputNames)
        && Unresolved.SequenceEqual(other.Unresolved);

    public override int GetHashCode() => HashCode.Combine(ValuesJson, OutputNames.Count, Unresolved.Count);
}

/// <summary>The tool's workspace is ready. There is nothing else to report.</summary>
public sealed record InitReport : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Init;
}

/// <summary>What applying the plan would change. The counts are null where the tool did not count.</summary>
/// <param name="Fingerprint">
/// A digest of every change the plan holds: each resource address with its actions. The apply plans again and goes on
/// only when its own plan has the same fingerprint, so nothing that was not approved is applied.
/// </param>
/// <param name="Changes">
/// Each resource the plan would act on, by its address, sorted; null where the plan could not be read resource by
/// resource. At most <see cref="Core.Automation.PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="Omitted">How many more it would act on than <paramref name="Changes"/> names.</param>
public sealed record PlanReport(
    bool HasChanges,
    int? Add,
    int? Change,
    int? Destroy,
    string? Fingerprint = null,
    IReadOnlyList<PlannedChange>? Changes = null,
    int Omitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Plan;

    public override string? PlannedChanges => Fingerprint;

    public bool Equals(PlanReport? other) =>
        other is not null
        && (HasChanges, Add, Change, Destroy, Fingerprint, Omitted)
        == (other.HasChanges, other.Add, other.Change, other.Destroy, other.Fingerprint, other.Omitted)
        && PlannedChange.SameList(Changes, other.Changes);

    public override int GetHashCode() => HashCode.Combine(Type, HasChanges, Add, Change, Destroy, Fingerprint, Changes?.Count);
}

/// <summary>One thing a plan or a diff would act on, and what it would do to it.</summary>
/// <param name="Address">
/// A Terraform resource's address, such as <c>aws_s3_bucket.logs</c>, or a Kubernetes object as
/// <c>namespace/Kind/name</c>, or <c>Kind/name</c> where it names no namespace.
/// </param>
/// <param name="Kubernetes">What names a Kubernetes object; null for a Terraform resource.</param>
public sealed record PlannedChange(string Address, ChangeAction Action, KubernetesObject? Kubernetes = null)
{
    /// <summary>Whether two lists name the same changes in the same order; two absent lists agree.</summary>
    public static bool SameList(IReadOnlyList<PlannedChange>? left, IReadOnlyList<PlannedChange>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right);

    /// <summary>
    /// Whether a plan made again does only less of what was approved: every change it holds is one the approved plan
    /// named, with the same action, or the half of an approved replacement that is left. Both lists must be whole.
    /// </summary>
    /// <remarks>
    /// What an interrupted apply leaves (finding 35 of the AKS install test of 1.0.0): it had made part of the approved
    /// changes, so the plan made again lists the rest, and its fingerprint differs. A list cut short could hide a change
    /// that was never approved, so either one being cut short is never "less".
    /// </remarks>
    public static bool OnlyLessOf(
        IReadOnlyList<PlannedChange>? approved, int approvedOmitted, IReadOnlyList<PlannedChange>? now, int nowOmitted) =>
        BeyondApproved(approved, approvedOmitted, now, nowOmitted) is null;

    /// <summary>
    /// What makes a plan made again more than less of what was approved, said for the person who has to ask for it
    /// again: the first change the approved plan did not hold, or that a list was cut short. Null where it is only less.
    /// </summary>
    public static string? BeyondApproved(
        IReadOnlyList<PlannedChange>? approved, int approvedOmitted, IReadOnlyList<PlannedChange>? now, int nowOmitted)
    {
        if (approved is null || now is null || approvedOmitted > 0 || nowOmitted > 0)
            return "more changes than can be compared one by one";

        var allowed = approved.ToDictionary(change => change.Address, change => change.Action, StringComparer.Ordinal);

        foreach (var change in now)
        {
            if (!allowed.TryGetValue(change.Address, out var action))
                return $"{Named(change)}, which the approved plan did not name";

            if (action != change.Action
                && !(action == ChangeAction.Replace && change.Action is ChangeAction.Create or ChangeAction.Delete))
            {
                return $"{Named(change)}, where the approved plan had {action.ToString().ToLowerInvariant()}";
            }
        }

        return null;
    }

    private static string Named(PlannedChange change) => $"{change.Action.ToString().ToLowerInvariant()} {change.Address}";
}

/// <summary>The chart's manifest is rendered. There is nothing else to report.</summary>
public sealed record RenderReport : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Render;
}

/// <summary>What installing the rendered manifest would change in the cluster.</summary>
/// <param name="ObjectsChanged">How many objects would be added, changed or removed, where the tool counted.</param>
/// <param name="Fingerprint">
/// A digest of the difference. The upgrade compares again and goes on only when its difference has the same
/// fingerprint.
/// </param>
/// <param name="Changes">
/// Each object the install would add, change or remove, sorted; null where the diff did not name them. At most
/// <see cref="Core.Automation.PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="Omitted">How many more objects change than <paramref name="Changes"/> names.</param>
public sealed record DiffReport(
    bool HasChanges,
    int? ObjectsChanged,
    string? Fingerprint = null,
    IReadOnlyList<PlannedChange>? Changes = null,
    int Omitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Diff;

    public override string? PlannedChanges => Fingerprint;

    public bool Equals(DiffReport? other) =>
        other is not null
        && (HasChanges, ObjectsChanged, Fingerprint, Omitted) == (other.HasChanges, other.ObjectsChanged, other.Fingerprint, other.Omitted)
        && PlannedChange.SameList(Changes, other.Changes);

    public override int GetHashCode() => HashCode.Combine(Type, HasChanges, ObjectsChanged, Fingerprint, Changes?.Count);
}

/// <summary>
/// The approved plan is applied: what the apply did to each resource the plan named, as the tool reported them one by
/// one. The next step reads what the instance published.
/// </summary>
/// <param name="Changes">
/// Each resource the plan named, sorted by address, with how its change ended; null where the tool's report could not
/// be read resource by resource, or the step only finished. At most
/// <see cref="Core.Automation.PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="Omitted">How many more the plan acted on than <paramref name="Changes"/> names.</param>
public sealed record ApplyReport(IReadOnlyList<AppliedChange>? Changes = null, int Omitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Apply;

    public bool Equals(ApplyReport? other) =>
        other is not null && Omitted == other.Omitted && AppliedChange.SameList(Changes, other.Changes);

    public override int GetHashCode() => HashCode.Combine(Type, Omitted, Changes?.Count);
}

/// <summary>What an apply or a destroy did to one resource the plan named, and how long it took.</summary>
/// <param name="Action">What the plan said it would do to it.</param>
/// <param name="Seconds">How long the tool took, where it said; a replacement's two halves added together.</param>
/// <param name="Kubernetes">What names a Kubernetes object; null for a Terraform resource.</param>
/// <param name="Error">
/// What went wrong with it, where the tool tied an error to it; at most
/// <see cref="Core.Automation.PlannedChangeList.MaxError"/> characters.
/// </param>
/// <param name="ExistingId">
/// The ID of what already stands at its address outside the tool's state, where the tool's error names one: what
/// adopting it imports (ADR012). Null for any other outcome.
/// </param>
public sealed record AppliedChange(
    string Address,
    ChangeAction Action,
    ChangeOutcome Outcome,
    int? Seconds = null,
    KubernetesObject? Kubernetes = null,
    string? Error = null,
    string? ExistingId = null)
{
    /// <summary>Whether two lists hold the same changes in the same order; two absent lists agree.</summary>
    public static bool SameList(IReadOnlyList<AppliedChange>? left, IReadOnlyList<AppliedChange>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right);
}

/// <summary>
/// The release is installed or upgraded: each object the approved difference named, done where Helm finished, or
/// unfinished where it failed, since Helm does not say object by object how far it got.
/// </summary>
/// <param name="Changes">Each object, sorted, with how its change ended; null where the difference named none.</param>
/// <param name="Omitted">How many more objects changed than <paramref name="Changes"/> names.</param>
public sealed record UpgradeReport(IReadOnlyList<AppliedChange>? Changes = null, int Omitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Upgrade;

    public bool Equals(UpgradeReport? other) =>
        other is not null && Omitted == other.Omitted && AppliedChange.SameList(Changes, other.Changes);

    public override int GetHashCode() => HashCode.Combine(Type, Omitted, Changes?.Count);
}

/// <summary>A Kubernetes object, as a chart renders it and a reader finds it in the cluster.</summary>
/// <param name="ApiVersion">Its <c>apiVersion</c>, such as <c>apps/v1</c>; null where the manifest gives none.</param>
/// <param name="Namespace">Null where it names none: a cluster-wide object, or one the release places.</param>
public sealed record KubernetesObject(string? ApiVersion, string Kind, string? Namespace, string Name);

/// <summary>The grace before a destroy: the time before which the instance may not be destroyed.</summary>
public sealed record AwaitGraceReport(DateTimeOffset NotBefore) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.AwaitGrace;
}

/// <summary>A slot that is emptying: how many placements are still in it.</summary>
/// <param name="Deadline">
/// When the drain meant the slot to be empty, where it set a time. It is only a note: nothing is removed when it
/// passes.
/// </param>
public sealed record AwaitEmptyReport(DateTimeOffset? Deadline, int Standing) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.AwaitEmpty;
}

/// <summary>A provision's turn: how much work on its environment it waits for. The step's reason names it.</summary>
/// <param name="Ahead">The provisions of its environment made before it that have not finished.</param>
/// <param name="Busy">The levels it builds that other work holds now.</param>
/// <param name="Waited">
/// False where nothing was ahead of it when it was reached. Ahead and Busy are zero once its turn has come, so only
/// this says whether it came at once.
/// </param>
public sealed record AwaitQueueReport(int Ahead, int Busy, bool Waited = false) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.AwaitQueue;
}

/// <summary>
/// A release's destination: how its queue treats releases of the same subject, and the release it waits behind or that
/// took it over. The step's reason names anything else it waits for: a freeze, a suspension, the environment being
/// built, or other work.
/// </summary>
/// <param name="Discipline">The queue's discipline, from on-release policy; null where the release leaves.</param>
public sealed record AwaitDestinationReport(
    ReleaseQueueDiscipline? Discipline,
    Guid? Behind = null,
    Guid? SupersededBy = null) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.AwaitDestination;
}

/// <summary>
/// A release finished in an environment: how many slots it deployed to, and how many placements it took away.
/// </summary>
public sealed record ExitDestinationReport(int Deployed, int TakenAway) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ExitDestination;
}

/// <summary>
/// What a drift check found at an instance (ADR005): each resource it read, those changed or gone since its tool last
/// applied and those still as the tool left them, by address.
/// </summary>
/// <param name="Drifted">
/// Each resource found changed or gone, sorted by address; at most
/// <see cref="Core.Automation.PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="Omitted">How many more were found than <paramref name="Drifted"/> names.</param>
/// <param name="Unchanged">
/// Each resource found as the tool left it, sorted by address, with what it holds; at most
/// <see cref="Core.Automation.PlannedChangeList.MaxListed"/>. Empty for a check made before they were listed.
/// </param>
/// <param name="UnchangedOmitted">How many more were found unchanged than <paramref name="Unchanged"/> names.</param>
public sealed record DriftReport(
    IReadOnlyList<DriftedResource> Drifted,
    int Omitted = 0,
    IReadOnlyList<UnchangedResource>? Unchanged = null,
    int UnchangedOmitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.CheckDrift;

    /// <summary>Whether anything was found changed outside Lembos.</summary>
    public bool FoundDrift => Drifted.Count > 0 || Omitted > 0;

    /// <summary>How many resources were found changed or gone, those named and those only counted.</summary>
    public int Count => Drifted.Count + Omitted;

    /// <summary>
    /// Whether everything that was deployed is gone: it was deleted outside Lembos, and a run makes it again. False
    /// where the lists were cut short, since what they leave out is not known.
    /// </summary>
    public bool FoundAllGone =>
        Drifted.Count > 0 && Omitted == 0 && Unchanged is { Count: 0 } && UnchangedOmitted == 0
        && Drifted.All(resource => resource.Change == DriftChange.Gone);

    /// <summary>
    /// What was found, as one digest: each resource changed, gone or extra, how, and the names of what changed in it.
    /// It leaves out the values, which a computed attribute changes on every refresh, and what a rule leaves out, which
    /// no one is told of. The same drift found again has the same digest; null where nothing was found.
    /// </summary>
    public string? Fingerprint => FoundDrift
        ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
        [
            .. Drifted
                .OrderBy(resource => resource.Address, StringComparer.Ordinal)
                .Select(resource => $"{resource.Address}|{resource.Change}|{string.Join(',', resource.Attributes)}"),
            $"+{Omitted}"
        ]))))
        : null;

    public bool Equals(DriftReport? other) =>
        other is not null && Omitted == other.Omitted && Drifted.SequenceEqual(other.Drifted)
        && UnchangedOmitted == other.UnchangedOmitted && (Unchanged ?? []).SequenceEqual(other.Unchanged ?? []);

    public override int GetHashCode() => HashCode.Combine(Drifted.Count, Omitted, Unchanged?.Count ?? 0, UnchangedOmitted);
}

/// <summary>
/// One resource a drift check found as the tool left it, apart from any changes the blueprint version's rules leave out
/// (<paramref name="LeftOut"/>), which are shown and not counted.
/// </summary>
/// <param name="Values">
/// What it holds, as one JSON object by attribute name. Null where it was too long to keep
/// (<see cref="Core.Automation.PlannedChangeList.MaxValues"/>).
/// </param>
/// <param name="Sensitive">Sensitive attributes, whose values are not in <paramref name="Values"/>.</param>
/// <param name="Kubernetes">What names a chart's object; null for a Terraform resource.</param>
/// <param name="Before">
/// What the tool left, the same way as <paramref name="Values"/>, where something a rule leaves out changed, so that
/// the change can be shown. Null otherwise, or where it was too long to keep.
/// </param>
/// <param name="LeftOut">What changed that a rule of the blueprint version leaves out; none where nothing did.</param>
public sealed record UnchangedResource(
    string Address,
    string? Values = null,
    IReadOnlyList<string>? Sensitive = null,
    KubernetesObject? Kubernetes = null,
    string? Before = null,
    IReadOnlyList<LeftOutChange>? LeftOut = null)
{
    public bool Equals(UnchangedResource? other) =>
        other is not null && Address == other.Address && Values == other.Values
        && (Sensitive ?? []).SequenceEqual(other.Sensitive ?? []) && Kubernetes == other.Kubernetes
        && Before == other.Before && (LeftOut ?? []).SequenceEqual(other.LeftOut ?? []);

    public override int GetHashCode() => HashCode.Combine(Address, Values, Before);
}

/// <summary>
/// A change a drift check found and did not count: a rule of the blueprint version leaves it out, as something other
/// than the tool is meant to change it, or its provider alone sets it (ADR005).
/// </summary>
/// <param name="Path">
/// What changed, as the rule names it: an attribute as <c>ignore_changes</c> writes it, <c>desired_capacity</c>; a
/// field of a chart's object as a JSON pointer, <c>/spec/replicas</c>.
/// </param>
/// <param name="Rule">
/// What the rule is for, as a sentence names it: <c>every aws_autoscaling_group</c>, <c>Deployment 'web'</c>.
/// </param>
/// <param name="ReadOnly">
/// Whether it is left out because it is read only: its provider sets it and no configuration can, such as
/// <c>latest_restorable_time</c>, so no apply would change it back. False where a rule of the blueprint version leaves
/// it out.
/// </param>
public sealed record LeftOutChange(string Path, string Rule, bool ReadOnly = false);

/// <summary>One resource a drift check found changed outside Lembos, as the tool reported it.</summary>
/// <param name="Attributes">
/// The names of its attributes, or the paths of its fields, that are not what the tool left, sorted; empty for one that
/// is gone or extra.
/// </param>
/// <param name="Before">
/// What the tool's state held, as one JSON object by name: every attribute of the resource, or only those that changed
/// where the whole was too long to keep. For a chart's object, the whole object as its release applies it. Null where
/// even that was too long (<see cref="Core.Automation.PlannedChangeList.MaxValues"/>), and for an extra object, which
/// the release does not hold. A check made before the whole was kept holds only what changed.
/// </param>
/// <param name="After">What was found now, the same way; null for one that is gone.</param>
/// <param name="Sensitive">
/// The attributes whose values the tool marks sensitive. Their values are in neither side: the reader is told only
/// whether each changed, by <paramref name="Attributes"/>, as the tool says it.
/// </param>
/// <param name="Kubernetes">What names a chart's object; null for a Terraform resource.</param>
/// <param name="LeftOut">
/// What else changed that a rule of the blueprint version leaves out: shown in both sides, and not in
/// <paramref name="Attributes"/>. None where nothing did.
/// </param>
/// <param name="ExistingId">
/// For one the state no longer records, the ID the deployment recorded it with, which an adoption imports it by. Null
/// where none was recorded, and for any other change.
/// </param>
public sealed record DriftedResource(
    string Address,
    DriftChange Change,
    IReadOnlyList<string> Attributes,
    string? Before = null,
    string? After = null,
    IReadOnlyList<string>? Sensitive = null,
    KubernetesObject? Kubernetes = null,
    IReadOnlyList<LeftOutChange>? LeftOut = null,
    string? ExistingId = null)
{
    public bool Equals(DriftedResource? other) =>
        other is not null && Address == other.Address && Change == other.Change && Attributes.SequenceEqual(other.Attributes)
        && Before == other.Before && After == other.After && (Sensitive ?? []).SequenceEqual(other.Sensitive ?? [])
        && Kubernetes == other.Kubernetes && (LeftOut ?? []).SequenceEqual(other.LeftOut ?? []) && ExistingId == other.ExistingId;

    public override int GetHashCode() => HashCode.Combine(Address, Change, Attributes.Count, Before, After);
}

/// <summary>
/// The approved destroy plan is applied: what it did to each resource, as an apply reports it. The next step ends the
/// instance.
/// </summary>
/// <param name="Changes">Each resource, with how its change ended, as in <see cref="ApplyReport.Changes"/>.</param>
/// <param name="Omitted">How many more the plan acted on than <paramref name="Changes"/> names.</param>
public sealed record DestroyReport(IReadOnlyList<AppliedChange>? Changes = null, int Omitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Destroy;

    public bool Equals(DestroyReport? other) =>
        other is not null && Omitted == other.Omitted && AppliedChange.SameList(Changes, other.Changes);

    public override int GetHashCode() => HashCode.Combine(Type, Omitted, Changes?.Count);
}

/// <summary>The release is uninstalled: each object it removed, as an upgrade reports them.</summary>
/// <param name="Changes">Each object, with how its removal ended, as in <see cref="UpgradeReport.Changes"/>.</param>
/// <param name="Omitted">How many more objects were removed than <paramref name="Changes"/> names.</param>
public sealed record UninstallReport(IReadOnlyList<AppliedChange>? Changes = null, int Omitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Uninstall;

    public bool Equals(UninstallReport? other) =>
        other is not null && Omitted == other.Omitted && AppliedChange.SameList(Changes, other.Changes);

    public override int GetHashCode() => HashCode.Combine(Type, Omitted, Changes?.Count);
}

/// <summary>The instance is ended, and what was deployed there ends as decommissioned.</summary>
/// <param name="StateVersionsDeleted">How many of the instance's Terraform state versions the platform deleted.</param>
public sealed record DecommissionReport(int StateVersionsDeleted) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.Decommission;
}

/// <summary>
/// What a module published once it was applied — the names of its outputs, and which of them are sensitive — and what
/// its state holds then.
/// </summary>
/// <remarks>
/// The output values are not here. They are the instance's, on its deployment, and a sensitive one is never shown.
/// </remarks>
/// <param name="Standing">
/// Each resource the state holds, sorted by address, with what it holds; null where the step read none, or ran before
/// these were kept. At most <see cref="Core.Automation.PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="StandingOmitted">How many more resources than <paramref name="Standing"/> names.</param>
public sealed record ReadOutputsReport(
    IReadOnlyList<string> OutputNames,
    IReadOnlyList<string> SensitiveNames,
    IReadOnlyList<StandingResource>? Standing = null,
    int StandingOmitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ReadOutputs;

    public bool Equals(ReadOutputsReport? other) =>
        other is not null && OutputNames.SequenceEqual(other.OutputNames) && SensitiveNames.SequenceEqual(other.SensitiveNames)
        && StandingResource.SameList(Standing, other.Standing) && StandingOmitted == other.StandingOmitted;

    public override int GetHashCode() => HashCode.Combine(Type, OutputNames.Count, SensitiveNames.Count, Standing?.Count);
}

/// <summary>
/// What a release published once it was installed — the names of the outputs its blueprint level maps, and which of
/// them are sensitive — and the objects it installed.
/// </summary>
/// <remarks>A chart has no outputs of its own; they come from the level's output mappings (ADR012).</remarks>
/// <param name="Standing">The release's manifest objects, as in <see cref="ReadOutputsReport.Standing"/>.</param>
/// <param name="StandingOmitted">How many more objects there are than <paramref name="Standing"/> names.</param>
public sealed record ReadStatusReport(
    IReadOnlyList<string> OutputNames,
    IReadOnlyList<string> SensitiveNames,
    IReadOnlyList<StandingResource>? Standing = null,
    int StandingOmitted = 0) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.ReadStatus;

    public bool Equals(ReadStatusReport? other) =>
        other is not null && OutputNames.SequenceEqual(other.OutputNames) && SensitiveNames.SequenceEqual(other.SensitiveNames)
        && StandingResource.SameList(Standing, other.Standing) && StandingOmitted == other.StandingOmitted;

    public override int GetHashCode() => HashCode.Combine(Type, OutputNames.Count, SensitiveNames.Count, Standing?.Count);
}

/// <summary>
/// One resource or object a deployment left in place, as its tool recorded it: a module's resource as its state holds
/// it, a chart's object as its release's manifest writes it. Not what the cloud or the cluster holds now: a drift check
/// reads that (ADR005).
/// </summary>
/// <param name="Address">Its address in the state, or a chart's object as <c>namespace/Kind/name</c>.</param>
/// <param name="Values">
/// What it holds, as one JSON object. Null where it was too long to keep
/// (<see cref="Core.Automation.PlannedChangeList.MaxValues"/>).
/// </param>
/// <param name="Sensitive">
/// Sensitive attributes, or a Secret's value paths, whose values are not in <paramref name="Values"/>.
/// </param>
/// <param name="Kubernetes">What names a chart's object; null for a Terraform resource.</param>
public sealed record StandingResource(
    string Address, string? Values = null, IReadOnlyList<string>? Sensitive = null, KubernetesObject? Kubernetes = null)
{
    public bool Equals(StandingResource? other) =>
        other is not null && Address == other.Address && Values == other.Values
        && (Sensitive ?? []).SequenceEqual(other.Sensitive ?? []) && Kubernetes == other.Kubernetes;

    public override int GetHashCode() => HashCode.Combine(Address, Values);

    /// <summary>Whether two lists hold the same resources in the same order; two absent lists agree.</summary>
    public static bool SameList(IReadOnlyList<StandingResource>? left, IReadOnlyList<StandingResource>? right) =>
        left is null ? right is null : right is not null && left.SequenceEqual(right);
}

/// <summary>
/// What a policy step found (ADR006): the verdict of each policy that applies at its checkpoints and, where they ask
/// people to agree, the approvals asked for and given.
/// </summary>
/// <param name="Checkpoints">The checkpoints it asked (<see cref="InstanceWorkflow.PolicyCheckpointsOf"/>).</param>
/// <param name="Approvals">Who has to agree, who did, and who said no; null where nobody is asked.</param>
public sealed record EvaluatePolicyReport(
    IReadOnlyList<PolicyEvaluationPhase> Checkpoints,
    IReadOnlyList<PolicyEvaluation> Verdicts,
    PolicyApprovals? Approvals = null) : StepReport
{
    public override WorkflowStepType Type => WorkflowStepType.EvaluatePolicy;

    /// <summary>What the verdicts ask people for, one requirement per policy; none where nobody is asked.</summary>
    public IReadOnlyList<ApprovalRequirement> Asks => ApprovalRequirement.From(Verdicts);

    /// <summary>
    /// The verdicts that check the work. It leaves out a policy whose rule passed and that only asks people to agree: a
    /// reader finds that policy among the approvals, not as a check that passed.
    /// </summary>
    public IReadOnlyList<PolicyEvaluation> Checks =>
        [.. Verdicts.Where(verdict => !(verdict is { Outcome: PolicyOutcome.Pass, RequiresApproval: true }))];

    /// <summary>Whether any verdict would block the next step.</summary>
    public bool Blocks => Verdicts.Any(verdict => verdict.IsBlocking);

    /// <summary>The blocking verdicts in a sentence, for the step that fails on them.</summary>
    public string BlockedBecause =>
        "Blocked by policy: "
        + string.Join(
            "; ",
            Verdicts.Where(verdict => verdict.IsBlocking).Select(verdict =>
                $"{verdict.PolicyName} ({verdict.Message ?? verdict.RuleSummary})"))
        + ".";

    public bool Equals(EvaluatePolicyReport? other) =>
        other is not null && Checkpoints.SequenceEqual(other.Checkpoints) && Verdicts.SequenceEqual(other.Verdicts)
        && Equals(Approvals, other.Approvals);

    public override int GetHashCode() => Verdicts.Aggregate(HashCode.Combine(Type, Checkpoints.Count), HashCode.Combine);
}
