using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows.Checks;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.Checks;

/// <summary>
/// Which steps of a check run after the ones before them, and what a step that does not run says — the reasons a
/// person reads on the check, and the decisions that keep a step from asking what an earlier one already answered.
/// </summary>
/// <remarks>
/// A step the work does not reach has to end with a reason, or its attempt never ends. These are the decisions the
/// workflow makes from what came before, asserted here because a wrong one passes silently: a slot level fetched after
/// the version's own artifact was not found, or a version recorded runnable on one level's answer.
/// </remarks>
[TestClass]
public sealed class ConnectionCheckStepsTests
{
    private static CheckStepOutcome Fetched(BlueprintVersionAvailability status) =>
        new(Found: new ArtifactProbeResult(status, null, "sha256:abc"));

    private static readonly CheckStepOutcome Found = Fetched(BlueprintVersionAvailability.Available);

    // ── The slot level's fetch ──

    // Why: a version is runnable only if each level can be fetched, and its own artifact's answer is the one its pin is
    // compared against — so the slot is asked only once the own one is found.
    [TestMethod]
    public void TheSlotLevel_IsFetched_OnlyOnceTheVersionsOwnArtifactIsFound()
    {
        Assert.IsNull(ConnectionCheckReasons.SlotNotFetched(Found, "execution-helm-checks"));

        Assert.AreEqual(
            "Not fetched: the version's own artifact was not found.",
            ConnectionCheckReasons.SlotNotFetched(Fetched(BlueprintVersionAvailability.NotFound), "execution-helm-checks"));
    }

    // Why: a fetch that could not ask is not one that asked and heard "not found"; telling them apart is what sends
    // somebody to the worker rather than to the repository.
    [TestMethod]
    public void TheSlotLevel_NotFetchedAfterAFailedOwnFetch_SaysTheFetchFailed()
    {
        var reason = ConnectionCheckReasons.SlotNotFetched(CheckStepOutcome.Failure, "execution-helm-checks");

        Assert.AreEqual("Not fetched: fetching the version's own artifact failed.", reason);
    }

    [TestMethod]
    public void TheSlotLevel_OfAVersionThatNoLongerHasOne_IsNotFetched()
    {
        Assert.AreEqual(
            "Not fetched: the version no longer has a slot level.",
            ConnectionCheckReasons.SlotNotFetched(Found, slotQueue: null));
    }

    // ── Keys ──

    // Why: a credential's use is found by its group's key; a key read wrongly would mark every use "no longer used".
    [TestMethod]
    public void ASourceAccessGroup_NamesTheTypeOfHostItAsks()
    {
        Assert.AreEqual("Git", CheckKeys.SourceTypeOf(CheckKeys.SourceAccess("Git")));
        Assert.AreEqual("Oci", CheckKeys.SourceTypeOf("source-access/Oci"));
        Assert.IsNull(CheckKeys.SourceTypeOf(CheckKeys.Identity));
        Assert.IsNull(CheckKeys.SourceTypeOf("source-access/"));
    }

    // ── A step that already ended ──

    // Why: activities run at least once. One run again after its step was completed must hand the workflow what the
    // first run found — the steps after a fetch are decided from it — rather than fetch again into an ended step.
    [TestMethod]
    public void AFetchThatAlreadyEnded_IsReportedAsItWasFound()
    {
        var ended = new GetWorkflowAttempt_WorkflowAttempt_Executions_Steps_StepExecution(
            CheckKeys.Fetch, StepStatus.Succeeded, reason: null,
            new GetWorkflowAttempt_WorkflowAttempt_Executions_Steps_Report_FetchArtifactReport(
                AvailabilityStatus.DigestMismatch, "moved", "sha256:def"));

        var outcome = CheckStepOutcomeReader.OutcomeOf(ended);

        Assert.AreEqual(new ArtifactProbeResult(BlueprintVersionAvailability.DigestMismatch, "moved", "sha256:def"), outcome.Found);
        Assert.IsFalse(outcome.Failed);
    }

    [TestMethod]
    public void AStepThatAlreadyEndedInactiveOrFailed_IsReportedSo()
    {
        var inactive = CheckStepOutcomeReader.OutcomeOf(
            new GetWorkflowAttempt_WorkflowAttempt_Executions_Steps_StepExecution(
                CheckKeys.Probe, StepStatus.Inactive, ConnectionCheckReasons.NoLongerUsedFor("Oci"), report: null));
        var failed = CheckStepOutcomeReader.OutcomeOf(
            new GetWorkflowAttempt_WorkflowAttempt_Executions_Steps_StepExecution(
                CheckKeys.Probe, StepStatus.Failed, reason: null, report: null));

        Assert.AreEqual("No longer used for Oci sources.", inactive.Inactive);
        Assert.IsTrue(failed.Failed);
        Assert.IsTrue(
            CheckStepOutcomeReader.OutcomeOf(null).Gone, "A step whose attempt is gone has nothing left to record on.");
    }
}
