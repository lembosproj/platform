namespace Lembos.Mail;

/// <summary>The colours of the platform's mail in one of the app theme's two schemes.</summary>
/// <remarks>
/// Copied from <c>LembosTheme</c> rather than referenced, because the Worker uses this library and does not use
/// MudBlazor. A test in the Identity suite checks every value against the theme's. So a theme change that forgets the
/// mail fails there, instead of leaving the mail looking like another product.
/// </remarks>
/// <param name="Background">The page around the card: the theme's <c>Background</c>.</param>
/// <param name="Border">The card's edge and its rules: the theme's <c>Divider</c>.</param>
/// <param name="Muted">Footnotes: the theme's <c>TextSecondary</c>.</param>
/// <param name="Contrast">
/// Text on a filled accent, such as the button or a flag: the theme's <c>PrimaryContrastText</c>.
/// </param>
/// <param name="WarningTint">The warning blended into the card, solid because Outlook draws no alpha.</param>
/// <param name="ErrorTint">The error blended into the card, likewise.</param>
public sealed record MailPalette(
    string Background,
    string Surface,
    string Border,
    string Text,
    string Muted,
    string Primary,
    string Contrast,
    string Warning,
    string WarningTint,
    string Error,
    string ErrorTint)
{
    /// <summary>What every client shows unless the reader's client asks for dark.</summary>
    public static MailPalette Light { get; } = new(
        Background: "#F4F4F5",
        Surface: "#FFFFFF",
        Border: "#E0E0E4",
        Text: "#000000",
        Muted: "#525252",
        Primary: "#5B46E5",
        Contrast: "#FFFFFF",
        Warning: "#D97706",
        WarningTint: "#FAEFE1",
        Error: "#E5484D",
        ErrorTint: "#FCE9EA");

    /// <summary>What a client that honours <c>prefers-color-scheme</c> shows a reader in dark mode.</summary>
    public static MailPalette Dark { get; } = new(
        Background: "#0A0A0A",
        Surface: "#141414",
        Border: "#262626",
        Text: "#EDEDED",
        Muted: "#A1A1A1",
        Primary: "#8B7CFF",
        Contrast: "#0A0A0A",
        Warning: "#F5A623",
        WarningTint: "#382B16",
        Error: "#FF6369",
        ErrorTint: "#3A2122");
}
