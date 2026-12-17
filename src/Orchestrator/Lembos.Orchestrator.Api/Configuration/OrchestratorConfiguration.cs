using Lembos.Core.Organization;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.Infrastructure.Automation;
using Lembos.Orchestrator.Infrastructure.Delivery;
using Lembos.Orchestrator.Infrastructure.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Persistence.Seeding;
using Lembos.Orchestrator.Infrastructure.Security;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Lembos.ServiceDefaults;
using Lembos.ServiceDefaults.Api.Auth;

namespace Lembos.Orchestrator.Api.Configuration;

/// <summary>
/// Everything this API reads from configuration.
/// </summary>
/// <remarks>
/// One type, so a reader can answer "what does the Orchestrator need to be given" by reading it rather than by
/// tracing call sites. Some sections, such as <see cref="ResourceServerConfig"/> and <see cref="CorsConfig"/>, are
/// shared shapes owned by <c>ServiceDefaults</c>, because how an API validates a token is not this service's
/// invention. That is also why another API gets them without extra work.
/// </remarks>
internal sealed record OrchestratorConfiguration(
    ResourceServerConfig? Identity,
    UserManagementConfig UserManagement,
    SampleDataConfig SampleData,
    DataProtectionConfig DataProtection,
    CorsConfig Cors,
    TranscriptsConfig Transcripts,
    AuditConfig Audit,
    DriftConfig Drift,
    DocumentationConfig Documentation,
    RateLimitConfig RateLimit,
    CredentialsConfig Credentials,
    WebhooksConfig Webhooks,
    InternalListenerConfig Internal);

internal static class OrchestratorConfigurationExtensions
{
    extension(IHostApplicationBuilder builder)
    {
        /// <summary>
        /// Binds and checks the whole configuration, once, before anything is composed from it.
        /// </summary>
        /// <remarks>
        /// <see cref="ResourceServerConfig"/> is nullable because the section is really optional. Without
        /// <c>Identity</c>, the API runs behind a scheme that authenticates nobody. So it can start before Identity is
        /// deployed, and every field answers 401 rather than 500.
        /// <para>
        /// A section that is present but only half configured is a different case, and it fails startup. A section
        /// that somebody wrote and got wrong is a mistake. A section that nobody wrote is a decision.
        /// </para>
        /// </remarks>
        public OrchestratorConfiguration AddOrchestratorConfiguration() =>
            builder.LoadConfiguration(load => new OrchestratorConfiguration(
                Identity: builder.Configuration.GetSection(ResourceServerConfig.SectionName).Exists()
                    // Resolved as it is loaded, so the issuer, the introspection base and the reference
                    // page's CSP all read a concrete origin from the same place.
                    ? load.Add<ResourceServerConfig>(ResourceServerConfig.SectionName)
                        .Resolved(builder.Configuration.ResolveServiceUrl)
                    : null,

                // Optional: SelfManaged is a working default, so a host started without the platform
                // contract still runs. Bound strictly all the same — a misspelled key here would leave this
                // service on SelfManaged while the Worker read DirectorySourced, and the platform
                // would accept edits that the next sync reverted.
                UserManagement: load.Add<UserManagementConfig>(
                    UserManagementConfig.SectionName, required: false),

                // Optional, and off when absent. The sample organization is invented data, so a deployment
                // that says nothing about it must get none — see SampleDataConfig. Bound strictly all the
                // same: a misspelled key here would leave a developer with an empty Portal and no reason
                // why, which is the failure this whole loader exists to prevent.
                SampleData: load.Add<SampleDataConfig>(
                    SampleDataConfig.SectionName, required: false),

                // Optional in shape, and required in substance outside development — the rule lives beside
                // the builder that knows the environment, as the Portal's does. What it protects is every
                // connected account's credential, so an unencrypted ring turns read access on one database
                // into read access on an organization's cloud.
                DataProtection: load.Add<DataProtectionConfig>(
                    DataProtectionConfig.SectionName, required: false),

                // Optional, and empty when absent — which now means no cross-origin access rather than any.
                // Read through the loader like everything else: this used to be a bare
                // builder.Configuration["AllowedOrigins"] three lines below a comment promising that nothing
                // in this host reaches for IConfiguration again, and it was the one setting that did.
                Cors: load.Add<CorsConfig>(CorsConfig.SectionName, required: false),

                // Optional: a disk and no retention are a working default for a host started without the platform
                // contract, which keeps every transcript. Bound strictly all the same — a bucket named under a
                // misspelled key would leave transcripts on a volume while the operator believed they were in S3.
                Transcripts: load.Add<TranscriptsConfig>(TranscriptsConfig.SectionName, required: false),

                // Optional for the same reason: absent keeps every entry, which is the answer that removes nothing.
                Audit: load.Add<AuditConfig>(AuditConfig.SectionName, required: false),

                // Optional for the same reason: absent checks nothing on a schedule, which changes nothing.
                Drift: load.Add<DriftConfig>(DriftConfig.SectionName, required: false),

                // Optional: absent reads up to the domain's limits, which are the contract's defaults.
                Documentation: load.Add<DocumentationConfig>(DocumentationConfig.SectionName, required: false),

                // Optional: the defaults are the budgets, argued where they are declared. Bound strictly all the
                // same — a window under a misspelled key would leave the default in force while the chart said
                // otherwise, and nobody finds that until the platform is refused under load.
                RateLimit: load.Add<RateLimitConfig>(RateLimitConfig.SectionName, required: false),

                // Optional: an installation that declares no credentials has every one registered in the Portal. Bound
                // strictly all the same — a declaration under a misspelled key would be a credential that never exists
                // while the chart says it does.
                Credentials: load.Add<CredentialsConfig>(CredentialsConfig.SectionName, required: false),

                // Optional: without it no webhook event can be sent, and the one owed says so. Bound strictly all the same
                // — an origin under a misspelled key would leave every event failing while the chart said where the
                // Portal is.
                Webhooks: load.Add<WebhooksConfig>(WebhooksConfig.SectionName, required: false),

                // Optional: a host composed without the platform contract has one listener, and nothing to gate. Bound
                // strictly all the same — a port under a misspelled key would leave the internal schema on the public
                // listener while the chart said otherwise.
                Internal: load.Add<InternalListenerConfig>(InternalListenerConfig.SectionName, required: false)));
    }
}
