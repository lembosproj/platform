using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using ComponentPage = Lembos.Portal.Components.Workspace.Components.Detail;
using EnvironmentPage = Lembos.Portal.Components.Platform.Environments.Detail;
using ResourcePage = Lembos.Portal.Components.Workspace.Resources.Detail;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>What the figures at the top of a detail page say when the read behind them is running, or failed.</summary>
[TestClass]
public class UnreadFiguresTests : PortalTestContext
{
    private const string Refusal = "The orchestrator refused this read.";

    private static readonly Guid Id = Guid.Parse("0198a0e4-0000-7000-8000-000000000001");

    [TestMethod]
    public void AFigure_ThatIsRead_ShowsItsValueNoteAndTone()
    {
        var cut = Figure(busy: false, error: null);

        Assert.AreEqual("nowhere", cut.Find(".stat-figure-warning").TextContent);
        Assert.AreEqual("nothing is installed", cut.Find(".stat-figure-detail").TextContent);
    }

    [TestMethod]
    public void AFigure_StillBeingRead_ShowsAPlaceholderAndNoNoteOrTone()
    {
        var cut = Figure(busy: true, error: null);

        Assert.AreEqual("…", cut.Find(".stat-figure-value").TextContent);
        Assert.IsEmpty(cut.FindAll(".stat-figure-detail, .stat-figure-warning"));
    }

    // Why: the page counts what it has, so after a failed read its value is "nowhere". Shown, that told the reader a
    // component had no placements when nobody had been able to ask.
    [TestMethod]
    public void AFigure_ThatCouldNotBeRead_SaysSoInsteadOfItsValue()
    {
        var cut = Figure(busy: false, error: Refusal);

        Assert.AreEqual("unknown", cut.Find(".stat-figure-value").TextContent);
        Assert.AreEqual("could not be read", cut.Find(".stat-figure-detail").TextContent);
        Assert.IsEmpty(cut.FindAll(".stat-figure-warning"));
    }

    // Why: a figure knows its read failed only if the page tells it, and a page that forgets looks right until then.
    [TestMethod]
    public void AComponent_WhoseDeliveryCouldNotBeRead_ClaimsNothingAboutIt()
    {
        Answers[typeof(IGetComponentResult)] = Stub.Of<IGetComponentResult>(
            new { Component = Stub.Of<IGetComponent_Component>(new { Id, QualifiedName = "checkout/cart-service" }) });
        Refusals[typeof(IGetComponentDeliveryResult)] = Refusal;

        AssertUnknown<ComponentPage>("Spec", "Placed", "Last rollout");
    }

    [TestMethod]
    public void AResource_WhoseDeliveryAndBuildCouldNotBeRead_ClaimsNothingAboutThem()
    {
        Answers[typeof(IGetResourceResult)] = Stub.Of<IGetResourceResult>(
            new { Resource = Stub.Of<IGetResource_Resource>(new { Id, QualifiedName = "ordering/orders-db" }) });
        Refusals[typeof(IGetResourceDeliveryResult)] = Refusal;
        Refusals[typeof(IGetResourceLastBuildResult)] = Refusal;

        AssertUnknown<ResourcePage>("Spec", "Placed", "Last build");
    }

    [TestMethod]
    public void AnEnvironment_WhoseLastBuildCouldNotBeRead_ClaimsNothingAboutIt()
    {
        Answers[typeof(IGetEnvironmentResult)] = Stub.Of<IGetEnvironmentResult>(
            new { Environment = Stub.Of<IGetEnvironment_Environment>(new { Id, Name = "prod" }) });
        Refusals[typeof(IGetLastBuildResult)] = Refusal;

        AssertUnknown<EnvironmentPage>("Last build");
    }

    private void AssertUnknown<TPage>(params string[] labels) where TPage : IComponent
    {
        Render<MudPopoverProvider>();

        var cut = Render(builder =>
        {
            builder.OpenComponent<TPage>(0);
            builder.AddComponentParameter(1, nameof(EntityDetailPageBase<object>.Id), Id);
            builder.CloseComponent();
        });

        cut.WaitForAssertion(() => CollectionAssert.AreEqual(
            labels,
            cut.FindAll(".stat-figure")
                .Where(figure => figure.QuerySelector(".stat-figure-value")!.TextContent == "unknown")
                .Select(figure => figure.QuerySelector(".stat-figure-label")!.TextContent)
                .ToList()));
    }

    private IRenderedComponent<StatFigure> Figure(bool busy, string? error)
    {
        Render<MudPopoverProvider>();

        return Render<StatFigure>(parameters => parameters
            .Add(figure => figure.Label, "Placed")
            .Add(figure => figure.Value, "nowhere")
            .Add(figure => figure.Detail, "nothing is installed")
            .Add(figure => figure.Tone, Color.Warning)
            .Add(figure => figure.Busy, busy)
            .Add(figure => figure.Error, error));
    }
}
