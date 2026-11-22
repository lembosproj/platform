using System.Globalization;
using Bunit;
using Lembos.Components.Services;
using Lembos.Portal.Components.Shared.Delivery;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The alerts above a component's or a resource's placements: one in a draining slot is its owner's to move, and one
/// past its drain's deadline is said apart, as an error.
/// </summary>
[TestClass]
public sealed class DrainAlertsTests : PortalTestContext
{
    private IRenderedComponent<DrainAlerts> Render(params DrainingPlacement[] placements)
    {
        Render<MudPopoverProvider>();

        return Render<DrainAlerts>(parameters => parameters
            .Add(alerts => alerts.Placements, (IReadOnlyList<DrainingPlacement>)placements));
    }

    // Why: a placement past its drain's deadline means its owner is late, which the server says (isOverdue). Shown as
    // the same warning as one still in time, the reader would not know the deadline has passed, or when it was.
    [TestMethod]
    public void AnOverduePlacement_IsAnError_ThatSaysWhenItsDrainWasDue()
    {
        var due = DateTimeOffset.UtcNow.AddDays(-2);

        var cut = Render(new DrainingPlacement(Guid.CreateVersion7(), "northwind/prod · eu-west", due, IsOverdue: true));

        var expected = Services.GetRequiredService<BrowserTimeProvider>().ToLocal(due)
            .ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        var alert = cut.Find(".mud-alert");
        Assert.Contains("mud-alert-outlined-error", alert.ClassName ?? "");
        Assert.Contains($"Has to leave northwind/prod · eu-west: its drain was due on {expected}.", alert.TextContent);
        Assert.HasCount(1, cut.FindAll(".mud-alert"));
    }

    // Why: overdue is the server's reading, not the clock's. A placement it does not mark keeps the warning, even when
    // its deadline is in the past by the reader's clock.
    [TestMethod]
    public void APlacementTheServerDoesNotMarkOverdue_KeepsTheWarning()
    {
        var cut = Render(new DrainingPlacement(
            Guid.CreateVersion7(), "northwind/prod · eu-west", DateTimeOffset.UtcNow.AddDays(-2), IsOverdue: false));

        var alert = cut.Find(".mud-alert");
        Assert.Contains("mud-alert-outlined-warning", alert.ClassName ?? "");
        Assert.Contains("Action needed.", alert.TextContent);
        Assert.DoesNotContain("Has to leave", alert.TextContent);
    }

    // Why: with nothing in a draining slot there is nothing to do, and an empty alert would say there is.
    [TestMethod]
    public void NothingDraining_SaysNothing()
    {
        var cut = Render();

        Assert.IsEmpty(cut.FindAll(".mud-alert"));
    }
}
