using System.Text.RegularExpressions;
using Lembos.Orchestrator.GraphQL.Client;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How a status the schema types as an enum looks.
/// </summary>
/// <remarks>
/// <b>Exhaustive by construction.</b> Each set is a switch with no default arm. So a value that the server adds is a
/// build error here (CS8509, and warnings fail the build), not a word that renders grey without warning. That drift is
/// what the enums exist to catch (ADR009). Sets that say nothing worth colouring, such as kinds and types, fall
/// through to neutral at the dispatcher, not inside a status's own switch.
/// <para>
/// The scale problem that the string tables solve with <see cref="StatusScale"/> does not arise here. A failed run and
/// a failed step are different types, so they cannot collide.
/// </para>
/// </remarks>
public static partial class StatusPresentation
{
    /// <summary>How a closed-set value looks, by its type.</summary>
    public static StatusStyle For(Enum? status) => status switch
    {
        null => Neutral,
        StepStatus value => For(value),
        AttemptStatus value => For(value),
        VersionStatus value => For(value),
        AvailabilityStatus value => For(value),
        HealthStatus value => For(value),
        InstanceLifecycle value => For(value),
        ExecutionTargetStatus value => For(value),
        BlueprintStatus value => For(value),
        ArtifactStatus value => For(value),
        PlacementRuleStatus value => For(value),
        PolicyStatus value => For(value),
        PrincipalStatus value => For(value),
        SlotStatus value => For(value),
        VerificationStatus value => For(value),
        ApiStatus value => Archived(value == ApiStatus.Archived),
        BusinessDomainStatus value => Archived(value == BusinessDomainStatus.Archived),
        ComponentStatus value => Archived(value == ComponentStatus.Archived),
        ResourceStatus value => Archived(value == ResourceStatus.Archived),
        SoftwareSystemStatus value => Archived(value == SoftwareSystemStatus.Archived),
        EnvironmentStatus value => Archived(value == EnvironmentStatus.Archived),
        GroupStatus value => Archived(value == GroupStatus.Archived),
        RoleStatus value => Archived(value == RoleStatus.Archived),
        _ => Neutral
    };

    /// <summary>The value as words: <c>RolledBack</c> becomes "Rolled back".</summary>
    public static string Label(Enum value) =>
        Words().Replace(value.ToString(), " $1").ToLowerInvariant() is var spaced && spaced.Length > 0
            ? char.ToUpperInvariant(spaced[0]) + spaced[1..]
            : spaced;

    [GeneratedRegex(@"(?<=[a-z])([A-Z])")]
    private static partial Regex Words();

    private static readonly StatusStyle ArchivedStyle =
        new(Color.Warning, Explanation: "Archived: still described here, no longer in use.");

    private static StatusStyle Archived(bool archived) => archived ? ArchivedStyle : Neutral;

    private static StatusStyle For(StepStatus status) => status switch
    {
        StepStatus.Pending => new StatusStyle(Color.Default, Muted: true, Explanation: "Not started."),
        StepStatus.Running => new StatusStyle(Color.Info),
        StepStatus.Waiting => new StatusStyle(Color.Warning,
            Explanation: "Reached, and held by something outside it — its reason says what."),
        StepStatus.Succeeded => new StatusStyle(Color.Success),
        StepStatus.Failed => new StatusStyle(Color.Error, Explanation: "This command did not succeed."),
        StepStatus.Rejected => new StatusStyle(Color.Error, Explanation: "Someone rejected the plan. Nothing after it ran."),
        StepStatus.Skipped => new StatusStyle(Color.Default, Muted: true,
            Explanation: "Not run. This phase does not exist for this shape of run."),
        StepStatus.Inactive => new StatusStyle(Color.Default, Muted: true,
            Explanation: "Not run. Nothing it asks applied when it was reached."),
        // Muted, as the list and the graph draw it: stopped by somebody, not a wait and not a warning.
        StepStatus.Cancelled => new StatusStyle(Color.Default, Muted: true,
            Explanation: "Stopped by a cancel. What it printed up to then is kept."),
        StepStatus.Superseded => new StatusStyle(Color.Default, Muted: true,
            Explanation: "Not run. A newer release took its place.")
    };

    /// <remarks>
    /// An attempt succeeded when every step ended and none failed. A check that heard "unreachable" has still answered.
    /// Failed means a step that could not ask.
    /// </remarks>
    private static StatusStyle For(AttemptStatus status) => status switch
    {
        AttemptStatus.Running => new StatusStyle(Color.Info, Explanation: "Running now."),
        AttemptStatus.Succeeded => new StatusStyle(Color.Success, Explanation: "Every step ended, and each that ran answered."),
        AttemptStatus.Failed => new StatusStyle(Color.Error, Explanation: "A step could not do its work. Its error says why."),
        AttemptStatus.Rejected => new StatusStyle(Color.Error, Explanation: "Someone rejected the plan, so it was not applied."),
        AttemptStatus.Cancelled => new StatusStyle(Color.Default, Muted: true, Explanation: "Someone stopped it before it finished."),
        AttemptStatus.Superseded => new StatusStyle(Color.Default, Muted: true,
            Explanation: "A newer release took its place before it finished.")
    };

    private static StatusStyle For(VersionStatus status) => status switch
    {
        VersionStatus.Published => Neutral,
        VersionStatus.Draft => new StatusStyle(Color.Info, Explanation: "Draft: not yet offered to anyone."),
        VersionStatus.Deprecated => new StatusStyle(Color.Warning,
            Explanation: "Deprecated: still resolves for whatever pinned it; nothing new should."),
        VersionStatus.Withdrawn => new StatusStyle(Color.Error,
            Explanation: "Withdrawn: must not be used. Anything still pinned to it is a finding, not a working configuration.")
    };

    /// <remarks>Undecided is not a pass: an unchecked probe and a failed one are different facts.</remarks>
    private static StatusStyle For(AvailabilityStatus status) => status switch
    {
        AvailabilityStatus.Available => Neutral,
        AvailabilityStatus.Unknown => new StatusStyle(Color.Default, Muted: true,
            Explanation: "Nothing has reported yet. Not the same as a negative result — nothing has looked."),
        AvailabilityStatus.NotFound => new StatusStyle(Color.Error, Explanation: "The artifact is not at that coordinate any more."),
        AvailabilityStatus.Unauthorized => new StatusStyle(Color.Error,
            Explanation: "The registry refused the platform's credentials, so nothing here can say whether the artifact is there."),
        AvailabilityStatus.Unreachable => new StatusStyle(Color.Error,
            Explanation: "The source could not be reached. An outage rather than a missing artifact."),
        AvailabilityStatus.DigestMismatch => new StatusStyle(Color.Error,
            Explanation: "The pinned digest and the probed one disagree: the artifact moved under a reference meant to be immutable."),
        AvailabilityStatus.Error => new StatusStyle(Color.Error, Explanation: "The probe itself failed. Nothing was learned about the artifact.")
    };

    /// <remarks>
    /// Unhealthy is deliberately not drift: an instance running exactly the right versions can still fail.
    /// </remarks>
    private static StatusStyle For(HealthStatus status) => status switch
    {
        HealthStatus.Healthy => Neutral,
        HealthStatus.Unknown => new StatusStyle(Color.Default, Muted: true,
            Explanation: "Nothing has reported yet. Not the same as a negative result — nothing has looked."),
        HealthStatus.Degraded => new StatusStyle(Color.Warning, Explanation: "Degraded: working, and something under it is unwell."),
        HealthStatus.Unhealthy => new StatusStyle(Color.Error,
            Explanation: "Failing. Not drift — this may be running exactly what was asked for.")
    };

    /// <remarks>
    /// Pending is coloured. "Not drifted" on a pending instance means "nothing has been done", which does not mean that
    /// the instance is healthy.
    /// </remarks>
    private static StatusStyle For(InstanceLifecycle lifecycle) => lifecycle switch
    {
        InstanceLifecycle.Live => Neutral,
        InstanceLifecycle.Pending => new StatusStyle(Color.Info,
            Explanation: "Asked for, not yet built. Drift is not computed for these."),
        InstanceLifecycle.TearingDown => new StatusStyle(Color.Warning, Explanation: "Being removed."),
        InstanceLifecycle.TornDown => new StatusStyle(Color.Default, Muted: true,
            Explanation: "Removed. Kept as a record so history stays readable.")
    };

    /// <remarks>
    /// Draining is the status that looks fine and is not: the target is up and runs what it has, but takes nothing new.
    /// </remarks>
    private static StatusStyle For(ExecutionTargetStatus status) => status switch
    {
        ExecutionTargetStatus.Active => Neutral,
        ExecutionTargetStatus.Draining => new StatusStyle(Color.Warning,
            Explanation: "Draining: still running what is placed here, taking nothing new."),
        ExecutionTargetStatus.Decommissioned => new StatusStyle(Color.Default, Muted: true,
            Explanation: "Decommissioned: out of service. Nothing runs here.")
    };

    private static StatusStyle For(BlueprintStatus status) => status switch
    {
        BlueprintStatus.Active => Neutral,
        BlueprintStatus.Deprecated => new StatusStyle(Color.Warning,
            Explanation: "Deprecated: what already uses it keeps working; nothing new should start from it."),
        BlueprintStatus.Archived => ArchivedStyle
    };

    private static StatusStyle For(ArtifactStatus status) => status switch
    {
        ArtifactStatus.Available => Neutral,
        ArtifactStatus.Quarantined => new StatusStyle(Color.Warning,
            Explanation: "Quarantined: no rollout may use this build until it is released."),
        ArtifactStatus.Unavailable => new StatusStyle(Color.Error,
            Explanation: "The registry no longer holds this build. Nothing can deploy it again.")
    };

    private static StatusStyle For(PlacementRuleStatus status) => status switch
    {
        PlacementRuleStatus.Active => Neutral,
        PlacementRuleStatus.Suspended => new StatusStyle(Color.Warning, Explanation: "Suspended: not consulted until it is resumed."),
        PlacementRuleStatus.Archived => ArchivedStyle
    };

    private static StatusStyle For(PolicyStatus status) => status switch
    {
        PolicyStatus.Active => Neutral,
        PolicyStatus.Suspended => new StatusStyle(Color.Warning, Explanation: "Suspended: evaluated by nothing until it is resumed."),
        PolicyStatus.Archived => ArchivedStyle
    };

    private static StatusStyle For(PrincipalStatus status) => status switch
    {
        PrincipalStatus.Active => Neutral,
        PrincipalStatus.Invited => new StatusStyle(Color.Info, Explanation: "Invited: has not accepted yet, and cannot sign in."),
        PrincipalStatus.Archived => ArchivedStyle
    };

    private static StatusStyle For(SlotStatus state) => state switch
    {
        SlotStatus.Schedulable => Neutral,
        SlotStatus.Cordoned => new StatusStyle(Color.Info, Explanation: "Held: what is here stays and is kept current; nothing new lands."),
        SlotStatus.Draining => new StatusStyle(Color.Warning, Explanation: "Draining: being emptied. Nothing new lands, and nothing is rebuilt here.")
    };

    private static StatusStyle For(VerificationStatus status) => status switch
    {
        VerificationStatus.Reachable => Neutral,
        VerificationStatus.Unknown => new StatusStyle(Color.Default, Muted: true, Explanation: "Not checked yet."),
        VerificationStatus.Unauthorized => new StatusStyle(Color.Error, Explanation: "Reached, and refused the platform's credentials."),
        VerificationStatus.Unreachable => new StatusStyle(Color.Error, Explanation: "Could not be reached."),
        VerificationStatus.Misconfigured => new StatusStyle(Color.Error, Explanation: "Reached, and configured in a way the platform cannot use.")
    };
}
