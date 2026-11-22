using Bunit;
using Lembos.Components.Layout;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A wait — a spinner, a loading outline — drawn only once it has lasted a moment.
/// </summary>
[TestClass]
public class AfterAMomentTests : PortalTestContext
{
    // Why: most reads come back within a twentieth of a second, and a spinner or an outline drawn for that long and
    // swapped for the content reads as a flash. Until the moment passes the wait is only marked, which is what a dialog
    // over a sheet waits on before it is shown.
    [TestMethod]
    public void AWait_IsDrawnOnlyOnceItHasLastedAMoment()
    {
        var cut = Render<AfterAMoment>(parameters => parameters.AddChildContent("<p id=\"spinner\"></p>"));

        Assert.IsEmpty(cut.FindAll("#spinner"));
        Assert.HasCount(1, cut.FindAll("[aria-busy=true]"));

        cut.WaitForAssertion(() => Assert.HasCount(1, cut.FindAll("#spinner")));
        Assert.IsEmpty(cut.FindAll("[aria-busy=true]"));
    }

    // Why: a loading outline that waits a moment of its own, handed to a RequestState that already waited one, would be
    // drawn only after twice the moment.
    [TestMethod]
    public void AWaitInsideAnother_IsDrawnWithIt()
    {
        RenderFragment outline = builder => builder.AddMarkupContent(0, "<p id=\"outline\"></p>");
        RenderFragment inner = builder =>
        {
            builder.OpenComponent<AfterAMoment>(0);
            builder.AddComponentParameter(1, nameof(AfterAMoment.ChildContent), outline);
            builder.CloseComponent();
        };

        var cut = Render<AfterAMoment>(parameters => parameters.AddChildContent(inner));

        // The inner one exists only once the outer is shown; drawn in the same pass, it already shows the outline.
        cut.WaitForState(() => cut.FindComponents<AfterAMoment>().Count == 1);
        Assert.HasCount(1, cut.FindAll("#outline"));
        Assert.IsEmpty(cut.FindAll("[aria-busy=true]"));
    }
}
