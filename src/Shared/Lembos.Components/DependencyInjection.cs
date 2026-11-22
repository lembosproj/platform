using Blazored.LocalStorage;
using Lembos.Components.Middlewares;
using Lembos.Components.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace Lembos.Components;

public static class DependencyInjection
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddLembosComponents()
        {
            services.AddMudServices(options =>
            {
                options.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomRight;
                options.SnackbarConfiguration.NewestOnTop = false;
                options.SnackbarConfiguration.ShowCloseIcon = true;
                // Long enough to read a failure and reach the action, short enough not to stack up during a
                // sequence of successful commands.
                options.SnackbarConfiguration.VisibleStateDuration = 5000;
                options.SnackbarConfiguration.HideTransitionDuration = 500;
                options.SnackbarConfiguration.ShowTransitionDuration = 500;
                options.SnackbarConfiguration.SnackbarVariant = Variant.Filled;
            });

            services.AddBlazoredLocalStorage();
            services.AddScoped<IPersistentSnackbar, PersistentSnackbarService>();
            services.AddScoped<ICookieService, JsInteropCookieService>();
            services.AddScoped<LayoutService>();
            services.AddScoped<BreadcrumbService>();

            // Scoped, because the zone belongs to one person's circuit. The built-in TimeProvider stays a
            // singleton on system time — token expiry must not read a clock the client can move.
            services.AddScoped<BrowserTimeProvider>();

            return services;
        }
    }

    extension(IApplicationBuilder app)
    {
        /// <param name="formActionOrigins">
        /// Origins this host's pages may submit a form to, besides its own. An OpenID Provider needs its clients'
        /// redirect origins here, because it answers a successful authorization with <c>response_mode=form_post</c>
        /// by a self-submitting form that targets the client. The Portal needs the Identity Server's origin, because
        /// its sign-out form redirects to the end-session endpoint.
        /// </param>
        public IApplicationBuilder UseCspMiddleware(params string[] formActionOrigins)
        {
            app.UseMiddleware<CspMiddleware>(new CspPolicy(formActionOrigins));
            return app;
        }
    }
}
