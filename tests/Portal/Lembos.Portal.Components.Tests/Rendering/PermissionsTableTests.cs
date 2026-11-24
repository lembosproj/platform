using Bunit;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Shared;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A set of permissions as a table: a row each, split into its parts, each area's rows together.</summary>
[TestClass]
public class PermissionsTableTests : PortalTestContext
{
    // Why: forty chips wrapped across the width gave the eye no column to run down. Split and sorted, "may it archive
    // components?" is one row to find under its area.
    [TestMethod]
    public void EachPermission_IsARow_SplitIntoItsParts_AndSortedByArea()
    {
        Render<MudPopoverProvider>();

        var cut = Render<PermissionsTable>(parameters => parameters
            .Add(table => table.Title, "Permissions")
            .Add(table => table.Permissions, [PermissionNames.OrganizationRolesManage, PermissionNames.CatalogComponentsArchive]));

        var rows = cut.Instance.Rows;
        Assert.HasCount(2, rows);
        Assert.AreEqual("catalog", rows[0].Area);
        Assert.AreEqual("components", rows[0].About);
        Assert.AreEqual("archive", rows[0].Allows);
        Assert.HasCount(2, cut.FindAll("tbody tr"));
    }

    // Why: with no rows, a search and a funnel promise rows that are not there.
    [TestMethod]
    public void WithNoPermissions_TheSearchIsDisabled()
    {
        var cut = Render<PermissionsTable>(parameters => parameters
            .Add(table => table.Title, "Permissions")
            .Add(table => table.Permissions, []));

        Assert.IsTrue(cut.Find(".panel-head-search input").HasAttribute("disabled"));
    }
}
