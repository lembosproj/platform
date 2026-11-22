using Lembos.Components.Icons;
using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

// The phase a transcript renders, apart from the component so C# outside it — the run models — reads it without the
// Razor generator having run (dotnet format's workspace does not run it). The glyphs too, which the steps sheet draws
// its step list with.
public partial class RunTranscript
{
    /// <summary>
    /// How long some phases took, end to end: a half of a run, or a whole run.
    /// </summary>
    /// <remarks>
    /// This is the span from the first phase starting to the last phase finishing, not the sum of the phases. The sum
    /// gives the same number today, but it would become wrong without warning as soon as anything in a stage runs in
    /// parallel.
    /// </remarks>
    internal static string Elapsed(IReadOnlyList<Phase> phases)
    {
        var started = phases.Select(phase => phase.StartedAt).OfType<DateTimeOffset>().ToList();

        if (started.Count == 0)
            return string.Empty;

        var from = started.Min();
        var completed = phases.Select(phase => phase.CompletedAt).OfType<DateTimeOffset>().ToList();

        // Still going where any phase has started and not finished.
        var running = phases.Any(phase => phase.IsRunning);
        var to = running || completed.Count == 0 ? DateTimeOffset.UtcNow : completed.Max();

        var elapsed = to - from;

        if (elapsed < TimeSpan.Zero)
            return string.Empty;

        return elapsed.TotalMinutes >= 1
            ? $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds}s"
            : $"{elapsed.TotalSeconds:0.#}s";
    }

    /// <summary>How long a phase took, or has been taking.</summary>
    internal static string Duration(Phase phase)
    {
        if (phase.StartedAt is not { } started)
            return string.Empty;

        var ended = phase.CompletedAt ?? DateTimeOffset.UtcNow;
        var elapsed = ended - started;

        // Negative where the clocks disagree, which is a fact about the servers rather than the run.
        if (elapsed < TimeSpan.Zero)
            return string.Empty;

        return elapsed.TotalMinutes >= 1
            ? $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds}s"
            : $"{elapsed.TotalSeconds:0.#}s";
    }

    /// <param name="starting">
    /// Whether the run is moving on to this phase: approved, or already going, with this phase not yet begun. It is
    /// drawn differently from a phase that nothing has touched. Those are the seconds right after somebody pressed
    /// Apply, and an unchanged icon there would look like an approval that did not work.
    /// </param>
    internal static string Glyph(StepStatus status, bool starting) => status switch
    {
        StepStatus.Succeeded => LembosIcons.Progress.Succeeded,
        // A person said no to the approvals a policy step asked for. It reads as a failure, and its reason says who and why.
        StepStatus.Failed or StepStatus.Rejected => LembosIcons.Progress.Failed,
        // Stopped by a person, or taken over by a newer release before it ended.
        StepStatus.Cancelled or StepStatus.Superseded => LembosIcons.Progress.Cancelled,
        // Both passed over with a reason: not needed this time, or nothing it asks applied when it was reached.
        StepStatus.Skipped or StepStatus.Inactive => LembosIcons.Progress.Skipped,
        StepStatus.Running => LembosIcons.Progress.Running,
        // Reached and held by something outside it — an approval, the queue — which its reason names.
        StepStatus.Waiting => LembosIcons.Progress.Waiting,
        StepStatus.Pending => starting
            ? LembosIcons.Progress.Waiting
            : LembosIcons.Progress.Pending
    };

    /// <summary>
    /// A phase's mark: the interrupted mark when the phase waits to be tried again, otherwise the mark of its status.
    /// </summary>
    internal static RenderFragment Mark(Phase phase, bool starting, Size size = Size.Small)
    {
        if (!phase.WasInterrupted)
            return Mark(phase.Status, starting, size);

        return builder =>
        {
            builder.OpenComponent<MudIcon>(0);
            builder.AddAttribute(1, nameof(MudIcon.Icon), LembosIcons.Ui.Replayed);
            builder.AddAttribute(2, nameof(MudIcon.Color), Color.Warning);
            builder.AddAttribute(3, nameof(MudIcon.Size), size);
            builder.CloseComponent();
        };
    }

    /// <summary>
    /// A step's mark: its glyph, in its status's colour. A running step gets the play mark that the list of work
    /// draws, in the running colour. A spinner would look larger than every other mark beside it.
    /// </summary>
    internal static RenderFragment Mark(StepStatus status, bool starting, Size size = Size.Small) => builder =>
    {
        builder.OpenComponent<MudIcon>(0);
        builder.AddAttribute(1, nameof(MudIcon.Icon), Glyph(status, starting));
        builder.AddAttribute(2, nameof(MudIcon.Color), Colour(status, starting));
        builder.AddAttribute(3, nameof(MudIcon.Size), size);
        builder.CloseComponent();
    };

    internal static Color Colour(StepStatus status, bool starting) => status switch
    {
        StepStatus.Succeeded => Color.Success,
        StepStatus.Failed or StepStatus.Rejected => Color.Error,
        StepStatus.Running => Color.Info,
        StepStatus.Waiting => Color.Warning,
        // A cancel is muted as the list and the graph draw it: somebody stopped it, which is neither a wait nor a warning.
        StepStatus.Cancelled or StepStatus.Skipped or StepStatus.Inactive or StepStatus.Superseded => Color.Default,
        StepStatus.Pending => starting ? Color.Info : Color.Default
    };

    /// <summary>A phase's finished transcript, as the step describes it without its text.</summary>
    /// <param name="OmittedLines">How many lines retention removed between the head and the tail.</param>
    public sealed record PhaseTranscript(
        long Bytes,
        long Lines,
        DateTimeOffset? RemovedAt,
        string? RemovalPolicy,
        string Head,
        string Tail,
        long OmittedLines)
    {
        public bool IsRemoved => RemovedAt is not null;
    }

    /// <summary>One phase of a run, as this renders it.</summary>
    /// <param name="Key">
    /// What the executor calls this phase. For Terraform this is <c>init</c>, <c>plan</c>, <c>apply</c> or
    /// <c>outputs</c>, and for Helm <c>render</c>, <c>diff</c> or <c>upgrade</c>. It is a label, not a key. A live
    /// chunk finds its pane by <see cref="Phase.StepId"/>, so the same name may appear in both halves of a run.
    /// Terraform's two workspace preparations are both an <c>init</c>.
    /// </param>
    /// <param name="Transcript">
    /// The finished transcript's totals and, once retention has removed it, what the step kept of it. The text itself
    /// is read by range when the phase is shown.
    /// </param>
    /// <param name="Stage">
    /// Which half of the run this phase belongs to, as the executor declared it. A decision separates two halves, and
    /// for a production run days can pass in between. So the halves are drawn as two things, not as one list of equal
    /// rows.
    /// <para>
    /// Null for a tool whose run has no halves. Those phases are grouped under a single heading with no label, which
    /// is what a run that goes straight through looks like.
    /// </para>
    /// </param>
    /// <param name="Summary">
    /// What the phase worked out, for a machine: a plan's own JSON rendering of itself. Null for a phase that produced
    /// nothing of the kind, which is most phases.
    /// </param>
    /// <param name="Note">
    /// What a step that the Orchestrator works itself shows in place of a transcript, taken from its report. For
    /// example: when a teardown's grace period ends, or that its instance was ended. Null for a step that a tool works,
    /// because that step prints its own transcript.
    /// </param>
    public sealed record Phase(
        string Key,
        string Label,
        Guid StepId,
        StepStatus Status,
        PhaseTranscript? Transcript,
        string? Error,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt,
        int Attempts,
        string? Stage = null,
        string? Summary = null,
        bool WasInterrupted = false,
        string? Note = null)
    {
        public bool IsRunning => Status == StepStatus.Running;

        public bool IsPending => Status == StepStatus.Pending;

        public bool IsSkipped => Status == StepStatus.Skipped;

        public bool HasFailed => Status == StepStatus.Failed;

        public bool WasCancelled => Status == StepStatus.Cancelled;

        /// <summary>Whether the step is over, so that its recorded transcript is the authority on it.</summary>
        /// <remarks>
        /// Skipped counts, and so does inactive. A step that never ran has a complete account of itself, because there
        /// is nothing to stream. Treating it as still open leaves a reader watching a pane that will never fill.
        /// </remarks>
        public bool HasEnded =>
            Status is StepStatus.Succeeded or StepStatus.Failed or StepStatus.Skipped or StepStatus.Inactive
                or StepStatus.Cancelled or StepStatus.Rejected or StepStatus.Superseded;
    }
}
