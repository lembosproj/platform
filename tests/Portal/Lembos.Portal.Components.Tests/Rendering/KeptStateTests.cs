using System.Text.RegularExpressions;
using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.States;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The state Lembos keeps for an instance or a slot, and the work holding its lock.</summary>
[TestClass]
public sealed class KeptStateTests : PortalTestContext
{
    private static readonly Guid ComponentId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000c1");
    private static readonly Guid HolderWorkflow = Guid.Parse("0198a0e4-0000-7000-8000-0000000000c2");

    private static IStateFileFields Locked(bool holderGone) =>
        Stub.Of<IStateFileFields>(new
        {
            Id = Guid.CreateVersion7(),
            Address = "0198a0e4000070008000000000000e01/eu-west/0198a0e4000070008000000000000c1",
            Versions = Stub.ListFor<IStateFileFields>(nameof(IStateFileFields.Versions),
                new { Serial = 4L, WrittenAt = DateTimeOffset.UtcNow.AddMinutes(-5) }),
            Lock = Stub.For<IStateFileFields>(nameof(IStateFileFields.Lock), new
            {
                Id = "lock-1",
                HolderId = Guid.CreateVersion7(),
                LockedAt = DateTimeOffset.UtcNow.AddMinutes(-2),
                Operation = "OperationTypeApply",
                Holder = holderGone
                    ? null
                    : Stub.ForNested<IStateFileFields>(nameof(IStateFileFields.Lock), "Holder", new
                    {
                        WorkflowId = HolderWorkflow,
                        WorkflowType = WorkflowType.Release,
                        Attempt = 1,
                        GroupKey = "prod/eu-west",
                        SubjectType = "component",
                        SubjectId = ComponentId,
                        SlotName = "eu-west"
                    })
            })
        });

    // Why: a lock left behind refuses every plan after it, and whoever releases it by hand needs to see what holds it
    // first. "Locked by run 01a1dc17" named an id nobody could open; the work's kind and place, a link away, say whether
    // it is still going.
    [TestMethod]
    public void ALock_NamesTheWorkHoldingIt_AndOpensIt()
    {
        Render<MudPopoverProvider>();

        var held = Render<KeptState>(parameters => parameters.Add(state => state.File, Locked(holderGone: false)));
        var gone = Render<KeptState>(parameters => parameters.Add(state => state.File, Locked(holderGone: true)));

        var link = held.FindAll("a").Single(anchor => anchor.TextContent.Contains("release"));
        Assert.AreEqual("release in eu-west", link.TextContent.Trim());
        Assert.Contains($"workflow={HolderWorkflow}", link.GetAttribute("href") ?? string.Empty);
        // The words around the link keep their spaces: "release in eu-westto apply" read as one word.
        var line = held.FindAll(".kept-state-line").Single(candidate => candidate.TextContent.Contains("Locked by", StringComparison.Ordinal));
        Assert.Contains("release in eu-west to apply", Regex.Replace(line.TextContent, @"\s+", " "));
        Assert.Contains("work that is gone", gone.Markup);
        Assert.DoesNotContain("run", held.Find(".kept-state").TextContent);
    }

    // Why: an address is made of ids, so a page that drew it named a state "default · 01a1dc79" and the foundation by its
    // whole address. The server says what each state keeps; a slot's list names the slot's level and each workload by
    // name, and never the foundation, which every slot shares and its own card shows.
    [TestMethod]
    public void ASlotsList_NamesEachStateByWhatItKeeps()
    {
        Answers[typeof(IGetSlotStateFilesResult)] = Stub.Of<IGetSlotStateFilesResult>(new
        {
            SlotStateFiles = Stub.ListFor<IGetSlotStateFilesResult>(
                nameof(IGetSlotStateFilesResult.SlotStateFiles),
                new
                {
                    Id = Guid.CreateVersion7(),
                    Address = "0198a0e4000070008000000000000e01/default/slot",
                    Versions = Stub.ListFor<IStateFileFields>(nameof(IStateFileFields.Versions)),
                    Instance = Stub.For<IStateFileFields>(nameof(IStateFileFields.Instance),
                        new { InstanceType = InstanceType.Slot, SlotName = "default" })
                },
                new
                {
                    Id = Guid.CreateVersion7(),
                    Address = "0198a0e4000070008000000000000e01/default/0198a0e4000070008000000000000c1",
                    Versions = Stub.ListFor<IStateFileFields>(nameof(IStateFileFields.Versions)),
                    Instance = Stub.For<IStateFileFields>(nameof(IStateFileFields.Instance),
                        new { InstanceType = InstanceType.Resource, SlotName = "default", SubjectName = "ordering/orders-db" })
                })
        });

        var cut = Render<KeptState>(parameters => parameters
            .Add(state => state.EnvironmentId, Guid.CreateVersion7())
            .Add(state => state.SlotName, "default"));

        Assert.AreSequenceEqual(
            ["The slot's level", "ordering/orders-db"],
            [.. cut.FindAll(".kept-state-what").Select(what => what.TextContent)]);
        Assert.DoesNotContain("0198a0e4", cut.Markup);
    }

    // Why: the environment id and the slot name never change, so the page re-rendering after a build never set them
    // again, and a slot's state said "serial 1, written 10 h ago" under a build that had just written serial 2.
    [TestMethod]
    public void ASlotsList_ReadsAgain_WhenTheEnvironmentsWorkSettles()
    {
        var environmentId = Guid.CreateVersion7();
        Answers[typeof(IGetSlotStateFilesResult)] = SlotStateAt(1);

        var cut = Render<KeptState>(parameters => parameters
            .Add(state => state.EnvironmentId, environmentId)
            .Add(state => state.SlotName, "default"));
        cut.WaitForAssertion(() => Assert.Contains("serial 1", cut.Markup));

        Answers[typeof(IGetSlotStateFilesResult)] = SlotStateAt(2);
        ActivityHub.Announce(new EntityActivity(environmentId, "environment", "changed", 2, DateTimeOffset.UtcNow));

        cut.WaitForAssertion(() => Assert.Contains("serial 2", cut.Markup), TimeSpan.FromSeconds(5));
    }

    private static IGetSlotStateFilesResult SlotStateAt(long serial) =>
        Stub.Of<IGetSlotStateFilesResult>(new
        {
            SlotStateFiles = Stub.ListFor<IGetSlotStateFilesResult>(
                nameof(IGetSlotStateFilesResult.SlotStateFiles),
                new
                {
                    Id = Guid.CreateVersion7(),
                    Address = "0198a0e4000070008000000000000e01/default/slot",
                    Versions = Stub.ListFor<IStateFileFields>(nameof(IStateFileFields.Versions),
                        new { Serial = serial, WrittenAt = DateTimeOffset.UtcNow }),
                    Instance = Stub.For<IStateFileFields>(nameof(IStateFileFields.Instance),
                        new { InstanceType = InstanceType.Slot, SlotName = "default" })
                })
        });
}
