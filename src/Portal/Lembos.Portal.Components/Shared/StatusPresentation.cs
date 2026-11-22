using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How a status string is coloured, and whether it is worth colouring at all.
/// </summary>
/// <param name="Color">The MudBlazor colour, which resolves per theme, so a status is easy to read in both.</param>
/// <param name="Muted">
/// True for the ordinary case. A catalogue where every row is green says nothing. Colour uses up the reader's
/// attention, and using it on "this one is fine, like the other two hundred" leaves none for the row that is not
/// fine. Muted values render as plain secondary text, so the coloured values are the ones that carry information.
/// </param>
/// <param name="Explanation">
/// Shown as a tooltip where the word alone is not the whole fact. This applies in particular to "unknown"
/// availability, which does not mean unavailable and must not be read as unavailable.
/// </param>
public sealed record StatusStyle(Color Color, bool Muted = false, string? Explanation = null);

/// <summary>
/// Which vocabulary a status word belongs to.
/// </summary>
/// <remarks>
/// <b>The same word means different things on different scales, and one dictionary cannot hold them.</b> "Failed" on
/// an environment means "never came up". On an execution step it means "this command did not exit zero". "Pending" on
/// a workload instance means "intent recorded, nothing provisioned". On a step it means "not started yet". If the
/// table were keyed on the bare word, the first entry written would win for every reader. A failed terraform apply
/// would then be explained as an environment that never became usable.
/// <para>
/// A named scale is looked up in its own table <b>only</b>, and never falls through to the shared one. A fall-through
/// would bring back exactly the collision that this scale exists to stop.
/// </para>
/// </remarks>
public enum StatusScale
{
    /// <summary>The shared catalogue vocabulary: lifecycle, availability, publication, health.</summary>
    Any,

    /// <summary>A run: from Requested to a terminal state.</summary>
    DeliveryRun,

    /// <summary>One step of a run, and the summaries a tree draws from a group of them.</summary>
    RunStep
}

/// <summary>
/// The Portal's one mapping from a status to how it looks.
/// </summary>
/// <remarks>
/// It has two halves. Statuses that the schema types as enums are styled in <c>StatusPresentation.Typed.cs</c>, with
/// one exhaustive switch per set. The code here serves the words that still arrive as strings: a catalogue entry's
/// lifecycle, the fields of records that are inputs as well as outputs (ADR009), and the words that a run tree makes
/// up for a half that has not begun. Matching is case-insensitive, because those strings come from several places
/// that do not all spell them the same way.
/// <para>
/// The tables are divided by <see cref="StatusScale"/> where a word really has more than one meaning. Callers that
/// name no scale get the shared catalogue table, which is what every page that reads a lifecycle or an availability
/// wants.
/// </para>
/// </remarks>
public static partial class StatusPresentation
{
    private static readonly StatusStyle Neutral = new(Color.Default, Muted: true);

    private static readonly Dictionary<string, StatusStyle> Styles = new(StringComparer.OrdinalIgnoreCase)
    {
        // ── Entity status ──
        // Active is the ordinary case and stays muted. Archived is not a failure, but it does change what the
        // row means — the thing is still described here and is no longer part of the platform.
        ["active"] = Neutral,
        ["archived"] = new StatusStyle(Color.Warning, Explanation: "Archived: still described here, no longer in use."),

        // ── Execution target status ──
        // Draining earns colour because it is the one that reads as fine and is not: the target is up, it is
        // running everything already placed on it, and nothing new may land there. Decommissioned is muted
        // for the opposite reason — it is over, and there is nothing to act on.
        ["draining"] = new StatusStyle(Color.Warning,
            Explanation: "Draining: still running what is placed here, taking nothing new."),
        ["decommissioned"] = new StatusStyle(Color.Default, Muted: true,
            Explanation: "Decommissioned: out of service. Nothing runs here."),

        // ── Environment status ──
        // The three non-terminal ones are kept apart on purpose. Never came up, came up and is unwell, and
        // stopped on the way up are three different problems with three different people to call, and
        // rendering them all as "not Available" is how the first looks like the second.
        // "available" is already the ordinary case on the availability scale below, and an environment
        // being Available means the same untroubled thing — so it is deliberately not repeated here.
        ["pendingbinding"] = new StatusStyle(Color.Info,
            Explanation: "Pending binding: provisioned, not yet bound to anything. Never been usable."),
        // Shared with instance health, where it means the same shape of thing: working, and not well.
        ["degraded"] = new StatusStyle(Color.Warning,
            Explanation: "Degraded: working, and something under it is unwell."),
        ["tearingdown"] = new StatusStyle(Color.Warning, Explanation: "Tearing down. Do not deliver anything here."),
        ["failed"] = new StatusStyle(Color.Error, Explanation: "Failed on the way up. Never became usable."),

        // ── Lifecycle ──
        // Production is muted for the same reason Active is: it is what most rows are. The two stages that
        // change what a consumer should do — do not depend on this yet, and migrate off this — are the ones
        // that get colour.
        ["production"] = Neutral,
        ["experimental"] = new StatusStyle(Color.Warning,
            Explanation: "Experimental: may change or vanish without notice."),
        ["beta"] = new StatusStyle(Color.Info, Explanation: "Beta: usable and supported, not yet carrying production traffic."),
        ["deprecated"] = new StatusStyle(Color.Warning, Explanation: "Deprecated: still running, consumers should migrate off."),
        ["retired"] = new StatusStyle(Color.Default, Muted: true, Explanation: "Retired: no longer running."),

        // ── Availability ──
        // Undecided is not a pass. An unchecked probe and a failed one are different facts, and rendering
        // both as the absence of green is how a version that cannot be fetched reads as one that can.
        ["available"] = Neutral,
        ["unavailable"] = new StatusStyle(Color.Error, Explanation: "The source could not be fetched."),
        // Shared by the availability scale and by instance health, which both use the word for the same
        // thing: nothing has reported. Worded without naming either mechanism, because a health reading that
        // said "never probed" would describe a check this platform does not perform.
        ["unknown"] = new StatusStyle(Color.Default, Muted: true,
            Explanation: "Nothing has reported yet. Not the same as a negative result — nothing has looked."),

        // The probe's own vocabulary, which says *why* rather than only that it failed — and the three
        // reasons want different people. NotFound and Unreachable are the artifact's or the network's;
        // Unauthorized is this platform's credentials, which is the one somebody here can fix.
        ["notfound"] = new StatusStyle(Color.Error, Explanation: "The artifact is not at that coordinate any more."),
        ["unauthorized"] = new StatusStyle(Color.Error,
            Explanation: "The registry refused the platform's credentials, so nothing here can say whether the artifact is there."),
        ["unreachable"] = new StatusStyle(Color.Error,
            Explanation: "The source could not be reached. An outage rather than a missing artifact."),
        // Not an outage and not a mistake — the bytes behind an immutable reference changed. It is the
        // reason pinning a digest is offered at all, so it is the loudest thing on this scale.
        ["digestmismatch"] = new StatusStyle(Color.Error,
            Explanation: "The pinned digest and the probed one disagree: the artifact moved under a reference meant to be immutable."),
        ["error"] = new StatusStyle(Color.Error, Explanation: "The probe itself failed. Nothing was learned about the artifact."),

        // ── Webhook ──
        // Sending is the ordinary case. Waiting is the one somebody has to act on: nothing reaches the endpoint until it
        // accepts the test event, so a mistyped URL reads as a row asking for attention rather than one quietly sending.
        ["sending"] = Neutral,
        ["waiting"] = new StatusStyle(Color.Warning,
            Explanation: "Its endpoint has not accepted the signed test event yet. Nothing else is sent there until it does."),
        ["paused"] = new StatusStyle(Color.Default,
            Explanation: "Paused by its group: nothing new is sent to it until it is resumed."),

        // ── Workload instance: health, then lifecycle ──
        // Healthy is muted for the usual reason — it is what most rows are. Unhealthy is the loud one, and
        // it is deliberately *not* drift: an instance running exactly the right versions and failing is an
        // application problem, and the two columns must not be read as one.
        ["healthy"] = Neutral,
        ["unhealthy"] = new StatusStyle(Color.Error,
            Explanation: "Failing. Not drift — this may be running exactly what was asked for."),

        // Live is the ordinary case. Pending carries colour because it is the state where "not drifted" means
        // "nothing has been done", which reads as a clean bill of health and is not one.
        ["live"] = Neutral,
        ["pending"] = new StatusStyle(Color.Info,
            Explanation: "Intent recorded, nothing provisioned yet. Drift is not computed for these."),
        ["terminating"] = new StatusStyle(Color.Warning, Explanation: "Being removed."),
        ["terminated"] = new StatusStyle(Color.Default, Muted: true,
            Explanation: "Removed. Kept as a record so history stays readable."),

        // ── Publication ──
        ["published"] = Neutral,
        ["draft"] = new StatusStyle(Color.Info, Explanation: "Draft: not yet offered to anyone."),
        // Withdrawn outranks deprecated and is not a quieter version of it: a deprecated version still
        // resolves for whatever pinned it, and anything still pinned to a withdrawn one is a finding.
        ["withdrawn"] = new StatusStyle(Color.Error,
            Explanation: "Withdrawn: must not be used. Anything still pinned to it is a finding, not a working configuration."),
        ["deprecatedversion"] = new StatusStyle(Color.Warning)
    };

    /// <summary>
    /// A run's own status, which is a record of an attempt, not the state of a thing.
    /// </summary>
    /// <remarks>
    /// <b>Success is not muted here, and that is the deliberate exception to the rule above.</b> Muting the ordinary
    /// case is right for a catalogue, where every row is a thing that mostly works and colour spent on "fine" leaves
    /// none for the row that is not. A run is not a thing. It is an attempt, and whether an attempt succeeded is the
    /// main fact that somebody opened the page for.
    /// <para>
    /// The two statuses that end a run without a failure are deliberately kept apart from Failed. "Nobody agreed to
    /// this" and "this broke" send a reader to different people.
    /// </para>
    /// </remarks>
    private static readonly Dictionary<string, StatusStyle> RunStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["requested"] = new StatusStyle(Color.Info, Explanation: "Asked for. No executor has picked it up yet."),
        ["validated"] = new StatusStyle(Color.Info, Explanation: "Accepted, and its phases are declared. Starting."),
        ["planned"] = new StatusStyle(Color.Warning,
            Explanation: "The plan is ready and somebody has to agree to it. Nothing has been changed yet."),
        ["approved"] = new StatusStyle(Color.Info,
            Explanation: "Agreed to. The applying half starts as soon as an executor takes it."),
        ["executing"] = new StatusStyle(Color.Info, Explanation: "Running now."),
        ["completed"] = new StatusStyle(Color.Success, Explanation: "Applied. What it built is there."),
        ["failed"] = new StatusStyle(Color.Error, Explanation: "The attempt stopped and did not finish. Read the transcript."),
        // Not a failure and not a synonym for Cancelled: somebody read this plan and said no.
        ["rejected"] = new StatusStyle(Color.Error,
            Explanation: "Somebody read the plan and refused it. Nothing was applied."),
        ["cancelled"] = new StatusStyle(Color.Warning,
            Explanation: "Stopped before it finished. Whatever it had already applied is still there."),
        ["cancelling"] = new StatusStyle(Color.Warning,
            Explanation: "Asked to stop. The tool has been interrupted and is finishing what it has in flight."),
        ["decommissioned"] = new StatusStyle(Color.Default, Muted: true,
            Explanation: "Torn down. Kept as a record so history stays readable."),
        ["awaitinginfrastructure"] = new StatusStyle(Color.Info,
            Explanation: "Waiting on the infrastructure this needs being made ready."),
        // Succeeded, then deliberately reversed. Rendering it as Failed would claim it never worked.
        ["rolledback"] = new StatusStyle(Color.Warning,
            Explanation: "Succeeded and was later reversed. Not a failure — it did what it set out to.")
    };

    /// <summary>
    /// One step of a run, plus the words that a tree makes up when it summarises a group of steps.
    /// </summary>
    /// <remarks>
    /// Pending here means "not started", which is the plain meaning. That is why it cannot share a table with the
    /// workload instance's Pending, where the same word means that intent is recorded and nothing is provisioned.
    /// Skipped is muted, not shown as a warning: a phase that does not exist for this shape of run is not a phase that
    /// went wrong.
    /// <para>
    /// The last three are not statuses that any aggregate serialises. They are what a tree says about a half of a run
    /// that has not begun. There are three answers, not one: still planning, waiting on a person, and agreed to but not
    /// yet picked up. A single "pending" for all three would make approving a plan appear to change nothing.
    /// </para>
    /// </remarks>
    private static readonly Dictionary<string, StatusStyle> StepStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pending"] = new StatusStyle(Color.Default, Muted: true, Explanation: "Not started."),
        ["running"] = new StatusStyle(Color.Info),
        // Coloured for the same reason a completed run is: a phase is an attempt, not a steady state.
        ["succeeded"] = new StatusStyle(Color.Success),
        ["failed"] = new StatusStyle(Color.Error, Explanation: "This command did not succeed."),
        ["skipped"] = new StatusStyle(Color.Default, Muted: true,
            Explanation: "Not run. This phase does not exist for this shape of run."),
        // Not a failure: the tool was asked to stop, and did.
        ["cancelled"] = new StatusStyle(Color.Warning,
            Explanation: "Stopped by a cancel. What it printed up to then is kept."),

        ["waiting"] = new StatusStyle(Color.Default, Muted: true, Explanation: "The half before this is still going."),
        ["needs approval"] = new StatusStyle(Color.Warning, Explanation: "Waiting for somebody to agree to the plan."),
        ["starting"] = new StatusStyle(Color.Info, Explanation: "Agreed to, and the executor is on its way.")
    };

    /// <summary>
    /// How a status word looks, on the scale it belongs to.
    /// </summary>
    /// <param name="scale">
    /// Which vocabulary <paramref name="status"/> is from. A named scale is looked up in its own table only. See
    /// <see cref="StatusScale"/> for why it must not fall through to the shared one.
    /// </param>
    public static StatusStyle For(string? status, StatusScale scale = StatusScale.Any)
    {
        if (status is not { Length: > 0 } value)
            return Neutral;

        var table = scale switch
        {
            StatusScale.DeliveryRun => RunStyles,
            StatusScale.RunStep => StepStyles,
            _ => Styles
        };

        return table.TryGetValue(value, out var style) ? style : Neutral;
    }
}
