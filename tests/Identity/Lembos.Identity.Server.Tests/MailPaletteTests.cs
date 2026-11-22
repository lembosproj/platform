using Lembos.Components.Services;
using Lembos.Mail;
using MudBlazor;
using MudBlazor.Utilities;

namespace Lembos.Identity.Server.Tests;

/// <summary>The platform's mail in the app theme's colours, light and dark.</summary>
/// <remarks>
/// Here because Identity is where both meet: it renders the theme on its sign-in page and sends mail through the
/// template, and the mail's palette is a copy the Worker can take without MudBlazor.
/// </remarks>
[TestClass]
public class MailPaletteTests
{
    private static string Hex(MudColor color) => color.ToString(MudColorOutputFormats.Hex);

    private static void AssertMatches(Palette theme, MailPalette mail)
    {
        Assert.AreEqual(Hex(theme.Background), mail.Background, ignoreCase: true, "Background");
        Assert.AreEqual(Hex(theme.Surface), mail.Surface, ignoreCase: true, "Surface");
        Assert.AreEqual(Hex(theme.Divider), mail.Border, ignoreCase: true, "Divider");
        Assert.AreEqual(Hex(theme.TextPrimary), mail.Text, ignoreCase: true, "TextPrimary");
        Assert.AreEqual(Hex(theme.TextSecondary), mail.Muted, ignoreCase: true, "TextSecondary");
        Assert.AreEqual(Hex(theme.Primary), mail.Primary, ignoreCase: true, "Primary");
        Assert.AreEqual(Hex(theme.PrimaryContrastText), mail.Contrast, ignoreCase: true, "PrimaryContrastText");
        Assert.AreEqual(Hex(theme.Warning), mail.Warning, ignoreCase: true, "Warning");
        Assert.AreEqual(Hex(theme.Error), mail.Error, ignoreCase: true, "Error");
    }

    // Why: the mail kept a palette the theme had long moved on from, and an invitation stopped looking like the page it
    // leads to — which is how a phishing message looks.
    [TestMethod]
    public void TheLightPalette_IsTheThemesLight() => AssertMatches(LembosTheme.Create().PaletteLight, MailPalette.Light);

    [TestMethod]
    public void TheDarkPalette_IsTheThemesDark() => AssertMatches(LembosTheme.Create().PaletteDark, MailPalette.Dark);
}
