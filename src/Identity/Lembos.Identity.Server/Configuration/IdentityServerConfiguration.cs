using Lembos.Core.Organization;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Configuration;

internal static class IdentityServerConfigurationExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        /// <summary>
        /// Binds and checks this service's whole configuration, once, before anything is composed against it.
        /// </summary>
        /// <remarks>
        /// A single root, because Identity's settings depend on each other: whether a signing key is required depends
        /// on the environment, and whether a client's base URL is required depends on its grant types. Validation stays
        /// on <see cref="IValidateOptions{TOptions}"/> rather than <c>IValidatableConfig</c>, because it needs the host
        /// environment.
        /// </remarks>
        /// <returns>
        /// The bound configuration, which composition needs directly: the Identity registration reads
        /// password and lockout policy from it while the container is still being built.
        /// </returns>
        public IdentityServerConfig AddIdentityServerConfiguration()
        {
            var config = new IdentityServerConfig();
            builder.Configuration.Bind(config);

            builder.Services.AddSingleton<IValidateOptions<IdentityServerConfig>, IdentityServerConfigValidator>();

            // Bound from the configuration root rather than copied property by property into a second
            // instance. The copy list named the three properties this type had at the time, so a fourth
            // added later bound into the local above — which composition reads — and never reached
            // IOptions<IdentityServerConfig>, which the rest of the service reads. Half the host would have seen the
            // configured value and half a default, with nothing to indicate the split.
            builder.Services.AddOptions<IdentityServerConfig>()
                .Configure<IConfiguration>((options, configuration) => configuration.Bind(options))
                .ValidateOnStart();

            // ── Who owns a person's details ──
            // The app host has always sent this to Identity; nothing here read it, because the *guards* are
            // per account — an account provisioned from a directory is refused a password whatever the mode
            // says. What the mode decides is what the account pages offer, which is a different question:
            // a directory-sourced installation should not present a local sign-in form and a set of
            // credential screens that every account it manages will be refused.
            var userManagement = new UserManagementConfig();
            builder.Configuration.GetSection(UserManagementConfig.SectionName).Bind(userManagement);
            builder.Services.AddSingleton(userManagement);

            return config;
        }
    }
}
