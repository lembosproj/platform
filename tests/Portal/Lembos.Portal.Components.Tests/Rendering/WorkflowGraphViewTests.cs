using System.Text.Json;
using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A workflow's graph as drawn: an environment's gates on its box's edges on either side of its work, a circle where it
/// has no gate, and lines that end in arrows.
/// </summary>
[TestClass]
public sealed class WorkflowGraphViewTests : PortalTestContext
{
    /// <summary>An environment's apply: its gate, then its foundation, then its one slot, all in one environment's box.</summary>
    private IRenderedComponent<WorkflowGraphView> AnEnvironmentsApply()
    {
        var graph = Stub.Of<IWorkflowGraphFields>(new
        {
            Nodes = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Nodes),
                new { Key = "gate", Label = "Gate", GroupKey = "gate", BoxKey = "env" },
                new { Key = "foundation", Label = "Foundation", GroupKey = "foundation", BoxKey = "env" },
                new { Key = "slot-default", Label = "default", GroupKey = "slot-default", BoxKey = "env" }),
            Edges = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Edges),
                new { From = "gate", To = "foundation" },
                new { From = "foundation", To = "slot-default" }),
            Boxes = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Boxes),
                new { Key = "stage", Title = "development" },
                new { Key = "env", Title = "northwind/sandbox", ParentKey = "stage" })
        });

        var work = new Dictionary<string, GroupWork>
        {
            ["gate"] = new(StepStatus.Succeeded, StepGroupType.Gate, null),
            ["foundation"] = new(StepStatus.Succeeded, StepGroupType.Provision, null),
            ["slot-default"] = new(StepStatus.Running, StepGroupType.Provision, null)
        };

        return Render<WorkflowGraphView>(parameters => parameters
            .Add(view => view.Graph, graph)
            .Add(view => view.Work, work)
            .Add(view => view.HrefFor, key => $"/work?group={key}"));
    }

    private static IReadOnlyList<string[]> LinesOf(IRenderedComponent<WorkflowGraphView> cut) =>
        JsonSerializer.Deserialize<string[][]>(cut.Find(".flow").GetAttribute("data-flow-edges")!)!;

    // Why: the gate is the environment's way in. Drawn half outside its box, it was clipped at the frame's edge and its
    // line ran across the box's title.
    [TestMethod]
    public void AnEnvironmentsGate_StandsInsideItsBox_BeforeItsWork()
    {
        var cut = AnEnvironmentsApply();

        var row = cut.Find(".graph-box .graph-box-row");
        Assert.AreEqual("gate", row.Children[0].GetAttribute("data-flow-node"));
        Assert.IsTrue(row.Children[0].ClassList.Contains("wf-gate"));
    }

    // Why: a gate on its box's edge says that the work inside comes after it. Lines from it to the first work, and from
    // the last work to the circle on the other side, only repeated that, a line per slot.
    [TestMethod]
    public void InsideABox_OnlyTheWorksOwnOrderIsDrawn_AndTheLinesEndInArrows()
    {
        var cut = AnEnvironmentsApply();

        Assert.AreEqual("out-env", cut.Find(".graph-box-row > .wf-edge > .wf-port").GetAttribute("data-flow-node"));
        Assert.AreSequenceEqual(["foundation>slot-default"], [.. LinesOf(cut).Select(line => $"{line[0]}>{line[1]}")]);
        Assert.AreEqual("true", cut.Find(".flow").GetAttribute("data-flow-arrows"));
    }

    /// <summary>
    /// A release into two environments: each an entry gate, a slot and an exit gate in its box, the second entered from
    /// the first's exit.
    /// </summary>
    private IRenderedComponent<WorkflowGraphView> AReleaseIntoTwoEnvironments()
    {
        var graph = Stub.Of<IWorkflowGraphFields>(new
        {
            Nodes = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Nodes),
                new { Key = "enter-sandbox", Label = "Entry", GroupKey = "enter-sandbox", BoxKey = "sandbox" },
                new { Key = "sandbox/default", Label = "default", GroupKey = "sandbox/default", BoxKey = "sandbox" },
                new { Key = "exit-sandbox", Label = "Exit", GroupKey = "exit-sandbox", BoxKey = "sandbox" },
                new { Key = "enter-prod", Label = "Entry", GroupKey = "enter-prod", BoxKey = "prod" },
                new { Key = "prod/eu-west", Label = "eu-west", GroupKey = "prod/eu-west", BoxKey = "prod" },
                new { Key = "exit-prod", Label = "Exit", GroupKey = "exit-prod", BoxKey = "prod" }),
            Edges = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Edges),
                new { From = "enter-sandbox", To = "sandbox/default" },
                new { From = "sandbox/default", To = "exit-sandbox" },
                new { From = "exit-sandbox", To = "enter-prod" },
                new { From = "enter-prod", To = "prod/eu-west" },
                new { From = "prod/eu-west", To = "exit-prod" }),
            Boxes = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Boxes),
                new { Key = "sandbox", Title = "northwind/sandbox" },
                new { Key = "prod", Title = "northwind/prod" })
        });

        var work = new Dictionary<string, GroupWork>
        {
            ["enter-sandbox"] = new(StepStatus.Succeeded, StepGroupType.Destination, null),
            ["sandbox/default"] = new(StepStatus.Succeeded, StepGroupType.Release, null),
            ["exit-sandbox"] = new(StepStatus.Succeeded, StepGroupType.Destination, null),
            ["enter-prod"] = new(StepStatus.Succeeded, StepGroupType.Destination, null),
            ["prod/eu-west"] = new(StepStatus.Running, StepGroupType.Release, null),
            ["exit-prod"] = new(null, StepGroupType.Destination, null)
        };

        return Render<WorkflowGraphView>(parameters => parameters
            .Add(view => view.Graph, graph)
            .Add(view => view.Work, work)
            .Add(view => view.HrefFor, key => $"/work?group={key}"));
    }

    // Why: an exit gate checks nothing yet, so a pill on the box's right edge read as a check that passed. It is the
    // box's small circle, which, like the entry gate, draws no line to the work in its box; and where nothing comes after
    // the environment, there is no circle, which led nowhere.
    [TestMethod]
    public void AnExitGate_IsTheBoxsCircle_OnlyWhereSomethingFollows_AndNoLineLeadsIntoIt()
    {
        var cut = AReleaseIntoTwoEnvironments();

        Assert.AreEqual(2, cut.FindAll(".wf-gate").Count);
        Assert.AreSequenceEqual(
            ["exit-sandbox"], [.. cut.FindAll(".wf-port").Select(port => port.GetAttribute("data-flow-node"))]);
        Assert.AreSequenceEqual(["exit-sandbox>enter-prod"], [.. LinesOf(cut).Select(line => $"{line[0]}>{line[1]}")]);
    }

    // Why: the work in a box sat closer to its right edge, a circle or nothing, than to its entry gate on the left. Each
    // edge keeps a slot as wide as a gate, so the work sits as far from both.
    [TestMethod]
    public void EachSideOfABox_KeepsASlotAsWideAsAGate()
    {
        var cut = AReleaseIntoTwoEnvironments();

        foreach (var row in cut.FindAll(".graph-box-row"))
        {
            Assert.IsTrue(row.Children[0].ClassList.Contains("wf-gate"));
            Assert.IsTrue(row.Children[^1].ClassList.Contains("wf-edge"));
        }
    }
}
