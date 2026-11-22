using Bunit;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Authorization;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// That an action is offered only to somebody holding the permission its contract declares.
/// </summary>
/// <remarks>
/// ADR017: gate on permission, never on role, and hide rather than disable. A button that 403s on click is one
/// of the screens that lies.
/// </remarks>
[TestClass]
public class PermissionViewTests : PortalTestContext
{
    private const string Gate = PermissionNames.CatalogComponentsWrite;

    private IRenderedComponent<PermissionView> Gated() =>
        Render<PermissionView>(parameters => parameters
            .Add(view => view.Permission, Gate)
            .AddChildContent("<button id=\"act\">Archive</button>")
            .Add(view => view.Denied, "<span id=\"why\">Read-only</span>"));

    [TestMethod]
    public void HoldingThePermission_ShowsTheAction()
    {
        Holding(Gate);

        var cut = Gated();

        Assert.HasCount(1, cut.FindAll("#act"));
        Assert.IsEmpty(cut.FindAll("#why"));
    }

    // Why: hidden rather than disabled — a disabled control invites a click and explains nothing. What takes
    // its place is whatever the page chose to say, usually nothing.
    [TestMethod]
    public void LackingThePermission_HidesTheAction_AndShowsTheDeniedContent()
    {
        Holding(PermissionNames.CatalogComponentsRead);

        var cut = Gated();

        Assert.IsEmpty(cut.FindAll("#act"));
        Assert.HasCount(1, cut.FindAll("#why"));
    }

    // Why: a role named after the permission is still not the permission. Roles are re-scoped at runtime
    // (ADR006), so a gate that read them would be right until the day it was not.
    [TestMethod]
    public void ARoleIsNotAPermission()
    {
        Authorization.SetRoles(Gate, "Administrator");

        var cut = Gated();

        Assert.IsEmpty(cut.FindAll("#act"));
    }

    [TestMethod]
    public void SignedOut_ShowsTheDeniedContent()
    {
        Authorization.SetNotAuthorized();

        var cut = Gated();

        Assert.IsEmpty(cut.FindAll("#act"));
        Assert.HasCount(1, cut.FindAll("#why"));
    }
}
