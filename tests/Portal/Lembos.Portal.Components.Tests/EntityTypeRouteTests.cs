using System.Reflection;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// That every kind the rail offers has a page behind it.
/// </summary>
/// <remarks>
/// The rail, the Overview and every cross-link build their URLs from <see cref="EntityType.Href"/>, so a kind
/// whose page is missing is a 404 from everywhere at once — and nothing else in the build notices, because a
/// link is a string. The Artifacts pages went missing exactly that way: a root-level <c>artifacts/</c> ignore
/// rule matched <c>Platform/Artifacts/</c> on a case-insensitive file system, so the pages existed on one
/// machine and in no checkout.
/// </remarks>
[TestClass]
public class EntityTypeRouteTests
{
    private static readonly HashSet<string> Routes =
    [
        .. typeof(EntityTypes).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<RouteAttribute>())
            .Select(route => route.Template)
    ];

    private static IEnumerable<object[]> BrowsableTypes() =>
        EntityTypes.All.Where(kind => kind.Browsable).Select(kind => new object[] { kind.Label });

    private static EntityType Named(string label) => EntityTypes.All.Single(kind => kind.Label == label);

    [TestMethod]
    [DynamicData(nameof(BrowsableTypes))]
    public void ABrowsableType_HasAListPage(string label)
    {
        var kind = Named(label);

        Assert.Contains(kind.Href, Routes, $"Nothing serves {kind.Href}, which the rail links to for {label}.");
    }

    // Why: the Overview and every reference links to one entity through HrefFor. The audit log and documentation are the
    // browsable kinds without a page per row: an audit entry is a row, and the list shows all of it; a documentation
    // match opens its entity's Docs tab.
    [TestMethod]
    [DynamicData(nameof(BrowsableTypes))]
    public void ABrowsableType_HasADetailPage(string label)
    {
        var kind = Named(label);
        if (kind == EntityTypes.AuditLog || kind == EntityTypes.Documentation)
            return;

        var template = $"{kind.Href}/{{Id:guid}}";

        Assert.Contains(template, Routes, $"Nothing serves {template}, the page a link to one {kind.Singular.ToLowerInvariant()} opens.");
    }
}
