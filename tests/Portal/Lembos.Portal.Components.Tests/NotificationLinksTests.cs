using Lembos.Portal.Components.Platform.Environments;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Notifications;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests;

/// <summary>Where each notification opens: the page its decision or its fix is made on (ADR019).</summary>
[TestClass]
public class NotificationLinksTests
{
    private static readonly Guid Id = Guid.CreateVersion7();
    private static readonly Guid Release = Guid.CreateVersion7();
    private static readonly Guid Workflow = Guid.CreateVersion7();

    // Why: an environment's work is on its Activity tab, by its workflow; a release is a workflow too. A slot named with no
    // workflow opens that slot, where its acts and what it hosts are.
    [TestMethod]
    public void AnEnvironmentsWorkOpensOnItsActivityTab_ByTheWorkflow_AndASlotOnItsAllocation()
    {
        Assert.AreEqual(
            EnvironmentLinks.Workflow(Id, Workflow),
            NotificationLinks.HrefFor("environment", Id, "eu-1", workflowId: Workflow));
        Assert.AreEqual(EnvironmentLinks.Workflow(Id, Release), NotificationLinks.HrefFor("environment", Id, releaseId: Release));
        Assert.AreEqual(EnvironmentLinks.Slot(Id, "eu-1"), NotificationLinks.HrefFor("environment", Id, "eu-1"));
        Assert.Contains($"tab={TabKeys.Activity}&{WorkflowLinks.WorkflowParam}={Workflow}", EnvironmentLinks.Workflow(Id, Workflow));
    }

    // Why: a component's or a resource's work is on its Activity tab too, by its workflow; a release is a workflow, so a
    // promotion opens the same way.
    [TestMethod]
    public void AComponentsOrAResourcesWorkOpensOnItsActivityTab_ByTheWorkflow()
    {
        Assert.AreEqual(
            WorkflowLinks.Workflow(EntityTypes.Resources.HrefFor(Id), Workflow),
            NotificationLinks.HrefFor("resource", Id, workflowId: Workflow));
        Assert.AreEqual(
            WorkflowLinks.Workflow(EntityTypes.Components.HrefFor(Id), Workflow),
            NotificationLinks.HrefFor("component", Id, "eu-1", workflowId: Workflow));
        Assert.AreEqual(
            WorkflowLinks.Workflow(EntityTypes.Resources.HrefFor(Id), Release),
            NotificationLinks.HrefFor("resource", Id, releaseId: Release));
    }

    // Why: a version that cannot be fetched is the blueprint's version, not the blueprint — opening the page on its
    // overview left the reader to find which of its versions failed.
    [TestMethod]
    public void AVersionOpensOnTheVersionsTab_WithItOpen()
    {
        Assert.AreEqual(
            $"{EntityTypes.Blueprints.HrefFor(Id)}?tab={TabKeys.Versions}&version=2.3.0",
            NotificationLinks.HrefFor("blueprint", Id, version: "2.3.0"));
    }

    // Why: a failed check is read in the check that found it — what it asked and its log — on its subject's Activity.
    // Opened on the subject's overview, the reader had to find the check among its work.
    [TestMethod]
    public void AFailedCheckOpensTheCheck_OnItsSubjectsActivity_AndAPlaceWithNoPageOpensNothing()
    {
        Assert.AreEqual(
            WorkflowLinks.Workflow(EntityTypes.Credentials.HrefFor(Id), Workflow),
            NotificationLinks.HrefFor("credential", Id, workflowId: Workflow));
        Assert.AreEqual(
            WorkflowLinks.Workflow(EntityTypes.ExecutionTargets.HrefFor(Id), Workflow),
            NotificationLinks.HrefFor("execution-target", Id, workflowId: Workflow));
        Assert.AreEqual(
            WorkflowLinks.Workflow(EntityTypes.Blueprints.HrefFor(Id), Workflow),
            NotificationLinks.HrefFor("blueprint", Id, version: "2.3.0", workflowId: Workflow));
        Assert.AreEqual(EntityTypes.Credentials.HrefFor(Id), NotificationLinks.HrefFor("credential", Id));
        Assert.IsNull(NotificationLinks.HrefFor("release", Id));
    }

    // Why: the Portal names the Orchestrator's topics by their strings; one missing here would render with no mark
    // and no filter, and nothing would fail.
    [TestMethod]
    public void EveryTopicTheOrchestratorSends_HasAFilterAndAMark()
    {
        Assert.AreSequenceEqual(
            [
                "PlanApprovalNeeded", "ReleaseApprovalNeeded", "InstanceWorkFailed", "ReleaseFailed", "CheckFailed", "DrainOverdue",
                "ReleaseAwaitsDependency", "InstanceDrifted"
            ],
            [.. NotificationTopics.Options.Select(option => option.Value)]);

        foreach (var (topic, _) in NotificationTopics.Options)
        {
            Assert.AreNotEqual(topic, NotificationTopics.Singular(topic));
            Assert.IsFalse(string.IsNullOrEmpty(NotificationTopics.Reaches(topic)));
        }
    }

    // Why: an overdue drain is a placement still in a slot past its deadline, and it is moved from the component's or
    // the resource's Distribution tab, where each placement is listed. Opened anywhere else, the owner would have to find
    // which of their placements is late.
    [TestMethod]
    public void AnOverdueDrain_OpensTheDistributionTab_InTheErrorColour()
    {
        Assert.AreEqual(
            $"{EntityTypes.Components.HrefFor(Id)}?tab={TabKeys.Distribution}", NotificationLinks.HrefFor("component", Id, "eu-1"));
        Assert.AreEqual(
            $"{EntityTypes.Resources.HrefFor(Id)}?tab={TabKeys.Distribution}", NotificationLinks.HrefFor("resource", Id, "eu-1"));
        Assert.AreEqual("Overdue drain", NotificationTopics.Singular(NotificationTopics.DrainOverdue));
        Assert.AreEqual(MudBlazor.Color.Error, NotificationTopics.Mark(NotificationTopics.DrainOverdue).Color);
    }
}
