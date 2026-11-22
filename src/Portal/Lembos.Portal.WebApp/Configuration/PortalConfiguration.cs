using Lembos.Core.Organization;
using Lembos.Portal.Components.Configuration;
using Lembos.ServiceDefaults;

namespace Lembos.Portal.WebApp.Configuration;

/// <summary>
/// Everything this Portal reads from configuration.
/// </summary>
internal sealed record PortalConfiguration(
    OidcClientConfig Identity,
    PlatformServicesConfig Services,
    UserManagementConfig UserManagement,
    DataProtectionConfig DataProtection,
    RateLimitConfig RateLimit) : IPortalConfiguration
{
    string IPortalConfiguration.IdentityUrl => Identity.Url;
}

internal static class PortalConfigurationExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        /// <summary>
        /// Binds and checks the whole of it, once, before anything is composed against it.
        /// </summary>
        /// <remarks>
        /// The first two sections are required. Unlike the Orchestrator, which can still answer 401 with no issuer, a
        /// Portal with no issuer can do nothing: every page needs a signed-in person.
        /// </remarks>
        public PortalConfiguration AddPortalConfiguration() =>
            builder.LoadConfiguration(load => new PortalConfiguration(
                Identity: load.Add<OidcClientConfig>(OidcClientConfig.SectionName)
                    .Resolved(builder.Configuration.ResolveServiceUrl),
                Services: load.Add<PlatformServicesConfig>(PlatformServicesConfig.SectionName),

                // Optional and defaulting to SelfManaged, exactly as the Orchestrator binds it — the app
                // host has been sending this key to the Portal since before there was a page to read it,
                // for precisely this moment. Bound strictly all the same: a misspelled key would leave the
                // Portal offering edits that the Orchestrator refuses, which is the disagreement the single
                // setting exists to prevent.
                UserManagement: load.Add<UserManagementConfig>(
                    UserManagementConfig.SectionName, required: false),

                DataProtection: AddKeyProtection(load, builder.Environment),

                // Optional: the defaults are the budgets, argued where they are declared.
                RateLimit: load.Add<RateLimitConfig>(RateLimitConfig.SectionName, required: false)));
    }

    /// <summary>
    /// The key-ring certificate, required everywhere but development.
    /// </summary>
    /// <remarks>
    /// The section is optional but the certificate is not. Without it the framework writes the key ring to Redis
    /// unencrypted, next to the tokens it encrypts, and only logs "No XML encryptor configured". Development is exempt,
    /// as in Identity: a clean checkout has no certificate and no session worth protecting.
    /// </remarks>
    private static DataProtectionConfig AddKeyProtection(
        ConfigurationLoader load,
        IHostEnvironment environment)
    {
        var dataProtection = load.Add<DataProtectionConfig>(
            DataProtectionConfig.SectionName, required: false);

        if (dataProtection.HasKeyProtectionCertificate || environment.IsDevelopment())
            return dataProtection;

        load.Fail(
            $"{DataProtectionConfig.SectionName}:"
            + $"{nameof(DataProtectionConfig.KeyProtectionCertificateBase64)} is required outside "
            + "development. Without it the Data Protection key ring is persisted to Redis unencrypted, "
            + "and read access to that store is enough to decrypt every signed-in session's access and "
            + "refresh tokens — which are held in the same store. Supply a base64-encoded PKCS#12 "
            + $"certificate, or a PEM pair in {nameof(DataProtectionConfig.KeyProtectionCertificatePem)} and "
            + $"{nameof(DataProtectionConfig.KeyProtectionPrivateKeyPem)}.");

        return dataProtection;
    }
}
