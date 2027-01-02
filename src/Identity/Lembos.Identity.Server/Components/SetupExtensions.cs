using Lembos.Components;
using Lembos.Identity.Server.Components.Utils;

namespace Lembos.Identity.Server.Components;

internal static class SetupExtensions
{
    extension(IServiceCollection services)
    {
        public void AddWebComponents()
        {
            services.AddLembosComponents();

            services.AddRazorComponents()
                .AddInteractiveServerComponents();

            services.AddResponseCompression(compressionOptions =>
            {
                compressionOptions.EnableForHttps = true;
                // Limit to compressing static text assets to mitigate user supplied data being compressed over HTTPS
                // See https://learn.microsoft.com/aspnet/core/performance/response-compression#compression-with-https for more information
                compressionOptions.MimeTypes =
                    ["text/javascript", "application/javascript", "text/css", "image/svg+xml"];
            });

            services.AddScoped<IdentityRedirectManager>();
        }
    }

    extension(WebApplication app)
    {
        /// <param name="formActionOrigins">
        /// The registered clients' origins. A successful authorization with <c>response_mode=form_post</c>, which the
        /// ASP.NET Core OIDC handler asks for by default, is answered by a self-submitting form that targets the
        /// client. With <c>form-action 'self'</c> alone, the sign-in would stop after the password is accepted.
        /// </param>
        /// <param name="consentRedirects">
        /// Where the consent form's answer may be redirected to besides, such as any port of a person's own machine. For
        /// the consent page alone, so that no page that takes a password may send a form there.
        /// </param>
        public void MapWebComponents(string[] formActionOrigins, string[] consentRedirects)
        {
            app.UseWhen(IsConsentPage, page => page.UseCspMiddleware([.. formActionOrigins, .. consentRedirects]));
            app.UseWhen(context => !IsConsentPage(context), page => page.UseCspMiddleware(formActionOrigins));

            app.MapStaticAssets();
            app.MapRazorComponents<App>()
                .AddInteractiveServerRenderMode();
        }
    }

    private static bool IsConsentPage(HttpContext context) =>
        context.Request.Path.StartsWithSegments("/connect/authorize/consent");
}
