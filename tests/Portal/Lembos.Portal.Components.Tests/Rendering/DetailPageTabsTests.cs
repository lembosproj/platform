using System.Reflection;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The tab keys every detail page declares, which the links of other pages and of notifications open.</summary>
[TestClass]
public class DetailPageTabsTests
{
    private static readonly Type[] DetailPages =
    [
        .. typeof(EntityTypes).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && IsDetailPage(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
    ];

    private static readonly HashSet<string> Keys =
    [
        .. typeof(TabKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
    ];

    private static bool IsDetailPage(Type? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(EntityDetailPageBase<>))
                return true;
        }

        return false;
    }

    private static IEnumerable<object[]> Pages() => DetailPages.Select(page => new object[] { page.FullName! });

    private static IReadOnlyList<string> TabsOf(string name)
    {
        var page = DetailPages.Single(page => page.FullName == name);
        var tabs = page.GetProperty("Tabs", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (IReadOnlyList<string>)tabs.GetValue(Activator.CreateInstance(page))!;
    }

    // Why: a link names a tab by its key — a version from a notification, an instance's spec version on its owner's
    // page. The component and resource pages named their Versions tab "version", so those links opened the Overview
    // and still looked right. One key per tab, from TabKeys, keeps every link landing.
    [TestMethod]
    [DynamicData(nameof(Pages))]
    public void ADetailPage_NamesItsTabsByTheSharedKeys_AndItsVersionsAsVersions(string name)
    {
        var tabs = TabsOf(name);

        Assert.IsTrue(tabs.All(Keys.Contains),
            $"{name} declares {string.Join(", ", tabs.Where(tab => !Keys.Contains(tab)))}, which TabKeys does not name.");
        Assert.IsTrue(tabs.All(tab => tab == TabKeys.Versions || !tab.Contains("version", StringComparison.OrdinalIgnoreCase)),
            $"{name} names a versions tab other than \"{TabKeys.Versions}\", so a link to one of its versions misses it.");
    }
}
