using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>What a run's step shows once retention has taken its transcript (ADR013).</summary>
[TestClass]
public class RunTranscriptTests : PortalTestContext
{
    private static readonly Guid StepId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000d1");

    // Why: a run page still has to say what happened after the transcript is gone — what ran, how it ended, and when
    // and why the rest went — rather than "nothing printed", which reads as a step that printed nothing.
    [TestMethod]
    public void ARemovedTranscript_ShowsItsBeginningAndEnd_AndSaysWhenAndWhy()
    {
        var removed = new RunTranscript.Phase(
            "apply", "Apply", StepId, StepStatus.Succeeded,
            new RunTranscript.PhaseTranscript(
                Bytes: 4_000_000,
                Lines: 52_000,
                RemovedAt: new DateTimeOffset(2027, 1, 21, 3, 0, 0, TimeSpan.Zero),
                RemovalPolicy: "Kept for 90 days",
                Head: "Terraform will perform the following actions:\n",
                Tail: "Apply complete! Resources: 212 added, 0 changed, 0 destroyed.\n",
                OmittedLines: 51_998),
            Error: null, StartedAt: null, CompletedAt: null, Attempts: 1, Stage: "apply");

        var cut = Render<RunTranscript>(parameters => parameters
            .Add(transcript => transcript.RunId, Guid.CreateVersion7())
            .Add(transcript => transcript.Phases, [removed])
            .Add(transcript => transcript.Focus, StepId));

        Assert.Contains("Kept for 90 days", cut.Markup);
        Assert.Contains("Terraform will perform", cut.Markup);
        Assert.Contains("Apply complete!", cut.Markup);
        Assert.Contains($"{51_998:N0} lines removed", cut.Markup);
    }

    // Why: a step's mark stands in a list of marks. A spinner for a running step stood larger than every glyph beside
    // it; the play mark the list of work draws keeps the list even, in the running colour.
    [TestMethod]
    public void ARunningSteps_Mark_IsThePlayMarkInTheRunningColour_NotASpinner()
    {
        var cut = Render(RunTranscript.Mark(StepStatus.Running, starting: false));

        Assert.IsEmpty(cut.FindAll(".mud-progress-circular"));
        Assert.Contains("mud-info-text", cut.Find("svg").ClassName!);
    }
}
