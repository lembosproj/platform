using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Overview;
using Lembos.Portal.Components.Platform.Environments;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Workflows;
using MudBlazor;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// The home page's failing group executions, as lines that open them. Which are failing is the server's: the last one at
/// each instance, where it failed.
/// </summary>
[TestClass]
public class OverviewResolverTests
{
    private static readonly DateTimeOffset At = new(2026, 9, 26, 9, 0, 0, TimeSpan.Zero);

    private static IGroupExecutionSummaryFields Failed(InstanceType level, string? slot, int minute = 0) =>
        Stub.Of<IGroupExecutionSummaryFields>(new
        {
            Id = Guid.CreateVersion7(),
            WorkflowId = Guid.CreateVersion7(),
            WorkflowType = level is InstanceType.Component ? WorkflowType.Release : WorkflowType.Provision,
            Attempt = 2,
            GroupKey = $"prod/{slot}",
            SubjectType = level.ToString().ToLowerInvariant(),
            SubjectId = Guid.CreateVersion7(),
            SubjectName = "checkout",
            EnvironmentId = (Guid?)Guid.CreateVersion7(),
            EnvironmentName = "prod",
            SlotName = slot,
            InstanceType = (InstanceType?)level,
            Status = StepStatus.Failed,
            EndedAt = (DateTimeOffset?)At.AddMinutes(minute)
        });

    // Why: a failure opens where it is acted on — its subject's Activity with its workflow open on the group that failed,
    // in the attempt it failed in — and reads as one.
    [TestMethod]
    public void AFailingDeploy_OpensItsGroupOnTheComponentsActivity_InTheErrorColour()
    {
        var failed = Failed(InstanceType.Component, "eu");

        var line = OverviewResolver.Failures([failed]).Single();

        Assert.AreEqual("Failed: roll out checkout", line.Title);
        Assert.AreEqual("to prod · eu", line.Detail);
        Assert.AreEqual(
            WorkflowLinks.Group(EntityTypes.Components.HrefFor(failed.SubjectId), failed.WorkflowId, 2, "prod/eu"), line.Href);
        Assert.AreEqual(Color.Error, line.Tone);
    }

    // Why: an environment's level is acted on from the environment's page, not a subject's — and opened on its workflow
    // alone, the reader had to find which group failed, and in which attempt.
    [TestMethod]
    public void AFailingFoundationOrSlotBuild_OpensItsGroupOnTheEnvironmentsActivity()
    {
        var foundation = Failed(InstanceType.Foundation, "default");
        var slot = Failed(InstanceType.Slot, "eu");

        var lines = OverviewResolver.Failures([foundation, slot]);

        Assert.AreEqual("Failed: build the prod foundation", lines[0].Title);
        Assert.AreEqual(
            EnvironmentLinks.Group(foundation.EnvironmentId!.Value, foundation.WorkflowId, 2, "prod/default"), lines[0].Href);
        Assert.AreEqual(EnvironmentLinks.Group(slot.EnvironmentId!.Value, slot.WorkflowId, 2, "prod/eu"), lines[1].Href);
    }

    // Why: the server lists what is failing newest first; the page keeps its order rather than working out its own.
    [TestMethod]
    public void Failures_KeepTheServersOrder()
    {
        var (newer, older) = (Failed(InstanceType.Resource, "eu", 10), Failed(InstanceType.Slot, "us", 0));

        var lines = OverviewResolver.Failures([newer, older]);

        Assert.AreSequenceEqual([At.AddMinutes(10), At], [.. lines.Select(line => line.When!.Value)]);
    }
}
