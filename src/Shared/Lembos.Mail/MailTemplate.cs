using System.Net;
using MimeKit;

namespace Lembos.Mail;

/// <summary>Builds the platform's mail so it looks like the same product as the sign-in page and the Portal.</summary>
/// <remarks>
/// <para>
/// A sign-in screen that looks like a different application is how a phishing page looks. The same is true of the
/// mail that sends someone to it. The colours are the app theme's (<see cref="MailPalette"/>). They are light unless
/// the reader's client asks for dark, as the app follows the reader's preference.
/// </para>
/// <para>
/// Written as tables with inline styles, and deliberately not as the CSS the site uses. Mail clients strip
/// stylesheets and ignore most of flexbox, and Outlook renders through Word. This is the shape that survives. The
/// inline styles carry the light palette, which every client shows. The dark palette is one
/// <c>prefers-color-scheme</c> block over class names. The clients that honour it apply it, and the rest ignore it. So
/// a client that does not understand the block shows a light message rather than half of a dark one. Every message
/// also carries a plain-text part, for the clients and filters that read nothing else.
/// </para>
/// </remarks>
public static class MailTemplate
{
    private static readonly MailPalette Light = MailPalette.Light;

    private const string LogoResourceName = "Lembos.Mail.Logo.png";
    private const string LogoContentId = "lembos-logo";

    /// <summary>A message with a single call to action.</summary>
    /// <param name="preheader">
    /// The line most clients show beside the subject in the message list. Set explicitly because otherwise they take
    /// whatever text comes first, which would be the heading.
    /// </param>
    /// <param name="body">Plain text. This method encodes it.</param>
    /// <param name="flag">
    /// What the message is, when it is a warning or an error. It is shown above the heading, and its colour is drawn
    /// across the card and around the body, so the reader sees a failure before reading a word of it.
    /// </param>
    public static MimeEntity Action(
        string heading,
        string preheader,
        string body,
        string actionUrl,
        string actionLabel,
        string footnote,
        MailFlag? flag = null)
    {
        var content = new BodyBuilder();
        var logo = TryAddLogo(content);

        var bodyCell = flag is null
            ? $"""
              <td class="lb-text" style="color:{Light.Text};font-size:15px;line-height:22px;padding-bottom:28px;">
                {Encode(body)}
              </td>
            """
            : $"""
              <td style="padding-bottom:28px;">
                <div class="lb-text lb-box-{Name(flag)}"
                     style="background-color:{TintOf(Light, flag)};border-left:4px solid {ColorOf(Light, flag)};
                            border-radius:4px;padding:12px 16px;color:{Light.Text};font-size:15px;line-height:22px;">
                  {Encode(body)}
                </div>
              </td>
            """;

        content.HtmlBody = Page(heading, preheader, logo is not null, $"""
              <tr>
                {bodyCell}
              </tr>
              <tr>
                <td align="center" style="padding-bottom:28px;">
                  <a href="{WebUtility.HtmlEncode(actionUrl)}" class="lb-button"
                     style="display:inline-block;background-color:{Light.Primary};color:{Light.Contrast};text-decoration:none;
                            font-size:15px;font-weight:600;padding:12px 28px;border-radius:4px;">
                    {Encode(actionLabel)}
                  </a>
                </td>
              </tr>
              <tr>
                <td class="lb-muted lb-rule"
                    style="color:{Light.Muted};font-size:13px;line-height:20px;border-top:1px solid {Light.Border};padding-top:20px;">
                  {Encode(footnote)}
                  <br><br>
                  If the button does not work, copy this address into your browser:<br>
                  <span class="lb-muted" style="color:{Light.Muted};word-break:break-all;">{WebUtility.HtmlEncode(actionUrl)}</span>
                </td>
              </tr>
            """, flag);

        content.TextBody = flag is null
            ? $"{heading}\n\n{body}\n\n{actionLabel}: {actionUrl}\n\n{footnote}\n"
            : $"[{flag.Text}] {heading}\n\n{body}\n\n{actionLabel}: {actionUrl}\n\n{footnote}\n";

        return content.ToMessageBody();
    }

    /// <summary>A message whose payload is a code to read rather than a link to follow.</summary>
    /// <param name="lead">What the code is, shown just above it: "Your password reset code is".</param>
    public static MimeEntity Code(string heading, string preheader, string lead, string code, string footnote)
    {
        var content = new BodyBuilder();
        var logo = TryAddLogo(content);

        content.HtmlBody = Page(heading, preheader, logo is not null, $"""
              <tr>
                <td align="center" class="lb-text" style="color:{Light.Text};font-size:15px;line-height:22px;padding-bottom:20px;">
                  {Encode(lead)}
                </td>
              </tr>
              <tr>
                <td align="center" style="padding-bottom:28px;">
                  <span class="lb-code"
                        style="display:inline-block;background-color:{Light.Background};border:1px solid {Light.Border};
                               border-radius:4px;padding:14px 24px;color:{Light.Text};
                               font-family:Consolas,Menlo,monospace;font-size:22px;letter-spacing:3px;">
                    {Encode(code)}
                  </span>
                </td>
              </tr>
              <tr>
                <td class="lb-muted lb-rule"
                    style="color:{Light.Muted};font-size:13px;line-height:20px;border-top:1px solid {Light.Border};padding-top:20px;">
                  {Encode(footnote)}
                </td>
              </tr>
            """);

        content.TextBody = $"{heading}\n\n{lead}\n\n    {code}\n\n{footnote}\n";

        return content.ToMessageBody();
    }

    private static string Page(string heading, string preheader, bool hasLogo, string rows, MailFlag? flag = null) => $"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width,initial-scale=1">
          <meta name="color-scheme" content="light dark">
          <meta name="supported-color-schemes" content="light dark">
          <style>{DarkScheme()}</style>
        </head>
        <body class="lb-page" style="margin:0;padding:0;background-color:{Light.Background};">
          <div style="display:none;max-height:0;overflow:hidden;opacity:0;">{Encode(preheader)}</div>
          <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" class="lb-page"
                 style="background-color:{Light.Background};padding:32px 12px;">
            <tr>
              <td align="center">
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"
                       class="lb-card{(flag is null ? string.Empty : $" lb-accent-{Name(flag)}")}"
                       style="max-width:480px;background-color:{Light.Surface};border:1px solid {Light.Border};
                              {(flag is null ? string.Empty : $"border-top:4px solid {ColorOf(Light, flag)};")}
                              border-radius:8px;padding:40px 32px;
                              font-family:'Public Sans',-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Arial,sans-serif;">
                  <tr>
                    <td align="center" style="padding-bottom:16px;">
                      {(hasLogo ? $"""<img src="cid:{LogoContentId}" width="72" height="72" alt="Lembos" style="display:block;border:0;">""" : string.Empty)}
                    </td>
                  </tr>
                  {(flag is null ? string.Empty : $"""
                  <tr>
                    <td align="center" style="padding-bottom:12px;">
                      <span class="lb-pill-{Name(flag)}"
                            style="display:inline-block;background-color:{ColorOf(Light, flag)};color:{Light.Contrast};
                                   border-radius:999px;padding:4px 12px;
                                   font-size:12px;font-weight:700;letter-spacing:.06em;text-transform:uppercase;">
                        {Encode(flag.Text)}
                      </span>
                    </td>
                  </tr>
                  """)}
                  <tr>
                    <td align="center" style="padding-bottom:24px;">
                      <span class="lb-text" style="color:{Light.Text};font-size:20px;font-weight:600;">{Encode(heading)}</span>
                    </td>
                  </tr>
                  {rows}
                </table>
              </td>
            </tr>
          </table>
        </body>
        </html>
        """;

    /// <summary>
    /// The dark palette over the light one's inline styles, for the clients that honour <c>prefers-color-scheme</c>.
    /// </summary>
    /// <remarks>
    /// <c>!important</c> because an inline style otherwise wins. The accent rules come after the card rule, because
    /// the card's border rule would otherwise overrule them.
    /// </remarks>
    private static string DarkScheme()
    {
        var dark = MailPalette.Dark;

        return $$"""
            :root { color-scheme: light dark; supported-color-schemes: light dark; }
            @media (prefers-color-scheme: dark) {
              .lb-page { background-color: {{dark.Background}} !important; }
              .lb-card { background-color: {{dark.Surface}} !important; border-color: {{dark.Border}} !important; }
              .lb-text { color: {{dark.Text}} !important; }
              .lb-muted { color: {{dark.Muted}} !important; }
              .lb-rule { border-top-color: {{dark.Border}} !important; }
              .lb-button { background-color: {{dark.Primary}} !important; color: {{dark.Contrast}} !important; }
              .lb-code { background-color: {{dark.Background}} !important; border-color: {{dark.Border}} !important; color: {{dark.Text}} !important; }
              .lb-accent-warning { border-top-color: {{dark.Warning}} !important; }
              .lb-accent-error { border-top-color: {{dark.Error}} !important; }
              .lb-pill-warning { background-color: {{dark.Warning}} !important; color: {{dark.Contrast}} !important; }
              .lb-pill-error { background-color: {{dark.Error}} !important; color: {{dark.Contrast}} !important; }
              .lb-box-warning { background-color: {{dark.WarningTint}} !important; border-left-color: {{dark.Warning}} !important; }
              .lb-box-error { background-color: {{dark.ErrorTint}} !important; border-left-color: {{dark.Error}} !important; }
            }
            """;
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private static string Name(MailFlag flag) => flag.Severity == MailSeverity.Error ? "error" : "warning";

    private static string ColorOf(MailPalette palette, MailFlag flag) =>
        flag.Severity == MailSeverity.Error ? palette.Error : palette.Warning;

    private static string TintOf(MailPalette palette, MailFlag flag) =>
        flag.Severity == MailSeverity.Error ? palette.ErrorTint : palette.WarningTint;

    /// <summary>The logo as an inline attachment, or <c>null</c> if it cannot be read.</summary>
    /// <remarks>
    /// Optional on purpose: a missing image is a cosmetic problem, and it must never be the reason someone cannot
    /// reset their password.
    /// </remarks>
    private static MimeEntity? TryAddLogo(BodyBuilder body)
    {
        var stream = typeof(MailTemplate).Assembly.GetManifestResourceStream(LogoResourceName);

        if (stream is null)
            return null;

        var logo = body.LinkedResources.Add("lembos-logo.png", stream, new ContentType("image", "png"));
        logo.ContentId = LogoContentId;

        return logo;
    }
}
