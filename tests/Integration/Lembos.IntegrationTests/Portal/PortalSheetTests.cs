using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Lembos.IntegrationTests.Portal;

/// <summary>Creating and editing through a sheet, as every form in the Portal does (ADR017).</summary>
[TestClass]
public sealed partial class PortalSheetTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AnApiIsCreatedThroughItsSheetAfterARefusalShownOnItsFieldThenRenamed()
    {
        var name = $"api-{Guid.NewGuid():N}"[..16];
        var failed = true;
        var portal = await PortalPage.SignedInAsync(ColorScheme.Light, PortalBrowser.Desktop);

        try
        {
            // Given the sheet for a new API, opened by its address
            await portal.GoAsync("/workspace/apis?dialog=new");
            await Expect(portal.Sheet).ToBeVisibleAsync();
            await portal.ExpectAccessibleAsync("The new API sheet");

            // When it is sent with a name the server refuses and no owner
            await portal.Sheet.GetByLabel("Namespace").FillAsync("e2e");
            await portal.Sheet.GetByLabel("Name", new LocatorGetByLabelOptions { Exact = true }).FillAsync("Not A Name");
            await portal.Sheet.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create" }).ClickAsync();

            // Then each refusal is shown under the field it is about, and the sheet stays open
            await Expect(portal.Sheet.GetByText(NameRule())).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
            await Expect(portal.Sheet.GetByText(OwnerRule())).ToBeVisibleAsync();
            await Expect(portal.Sheet).ToBeVisibleAsync();
            await portal.ExpectAccessibleAsync("The new API sheet, showing the server's refusals");
            await Expect(portal.Sheet.GetByLabel("Name", new LocatorGetByLabelOptions { Exact = true }))
                .ToHaveAccessibleDescriptionAsync(NameRule());

            // When the name and an owner are corrected
            await portal.Sheet.GetByLabel("Name", new LocatorGetByLabelOptions { Exact = true }).FillAsync(name);
            await portal.Sheet.GetByLabel("Owner").ClickAsync();
            await portal.Page.Locator(".mud-popover-open .mud-list-item").First.ClickAsync();
            await portal.Sheet.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Create" }).ClickAsync();

            // Then the API is created and the sheet closes
            await Expect(portal.Sheet).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
            await Expect(portal.Page.GetByText("API created.")).ToBeVisibleAsync();

            // When it is opened and renamed through its own sheet
            await portal.Page.Locator(".mud-main-content a", new PageLocatorOptions { HasText = $"e2e/{name}" }).First.ClickAsync();
            await Expect(portal.Page).ToHaveTitleAsync(new Regex($"e2e/{name}"), new PageAssertionsToHaveTitleOptions { Timeout = 30_000 });
            await portal.GoAsync($"{new Uri(portal.Page.Url).AbsolutePath}?dialog=rename");
            await portal.Sheet.GetByLabel("Name", new LocatorGetByLabelOptions { Exact = true }).FillAsync($"{name}-renamed");
            await portal.Sheet.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Rename" }).ClickAsync();

            // Then the page shows the new name
            await Expect(portal.Sheet).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = 30_000 });
            await Expect(portal.Page).ToHaveTitleAsync(new Regex($"e2e/{name}-renamed"), new PageAssertionsToHaveTitleOptions { Timeout = 30_000 });
            await portal.ExpectSettledAsync("The renamed API's page");

            failed = false;
        }
        finally
        {
            await portal.CloseAsync(TestContext, failed);
        }
    }

    [TestMethod]
    public async Task ASheetTakesTheFocusWhenItOpensAndGivesItBackWhenItCloses()
    {
        var failed = true;
        var portal = await PortalPage.SignedInAsync(ColorScheme.Light, PortalBrowser.Desktop);

        try
        {
            // Given the list's own act, focused from the keyboard
            await portal.GoAsync("/workspace/apis");
            await portal.ExpectSettledAsync("The APIs list");
            var opener = portal.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "New API" });
            await opener.FocusAsync();

            // When it opens its sheet with Enter
            await portal.Page.Keyboard.PressAsync("Enter");
            await Expect(portal.Sheet).ToBeVisibleAsync();

            // Then the focus is in the sheet, so the keyboard carries on from where the person now is
            Assert.IsTrue(await portal.Sheet.EvaluateAsync<bool>("sheet => sheet.contains(document.activeElement)"),
                "The sheet opened without the focus.");

            // When it is closed with Escape
            await portal.Page.Keyboard.PressAsync("Escape");
            await Expect(portal.Sheet).ToHaveCountAsync(0);

            // Then the focus is back on what opened it, not at the top of the page
            await Expect(opener).ToBeFocusedAsync();

            failed = false;
        }
        finally
        {
            await portal.CloseAsync(TestContext, failed);
        }
    }

    [GeneratedRegex("lowercase alphanumerics and hyphens")]
    private static partial Regex NameRule();

    [GeneratedRegex("Owner.* is required")]
    private static partial Regex OwnerRule();
}
