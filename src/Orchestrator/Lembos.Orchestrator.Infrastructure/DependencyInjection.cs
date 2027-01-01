using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Catalog;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Delivery.PlacementRules;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Automation;
using Lembos.Orchestrator.Infrastructure.Delivery;
using Lembos.Orchestrator.Infrastructure.Docs;
using Lembos.Orchestrator.Infrastructure.Notifications;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Persistence.Seeding;
using Lembos.Orchestrator.Infrastructure.ReadStores;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;
using Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;
using Lembos.Orchestrator.Infrastructure.ReadStores.Governance;
using Lembos.Orchestrator.Infrastructure.ReadStores.Infrastructure;
using Lembos.Orchestrator.Infrastructure.ReadStores.Organization;
using Lembos.Orchestrator.Infrastructure.Releases;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Lembos.Orchestrator.Infrastructure.Security;
using Lembos.Orchestrator.Infrastructure.States;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Lembos.ServiceDefaults.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lembos.Orchestrator.Infrastructure;

/// <remarks>
/// The host registers the DbContext itself, because it owns the connection string and the provider. That lets the
/// repository tests point the same model at SQLite while production points it at Postgres.
/// </remarks>
public static class DependencyInjection
{
    /// <summary>Migrations, then seeding: what the service cannot run without, then the optional sample.</summary>
    /// <remarks>
    /// The sample seeder is always registered and checks its own configuration, so one setting decides whether the
    /// sample is seeded.
    /// </remarks>
    public static IServiceCollection AddOrchestratorSeeding(
        this IServiceCollection services,
        PlatformSeedConfig platform)
    {
        services.AddSingleton(platform);
        services.AddScoped<SampleDataSeeder>();
        return services.AddMigration<OrchestratorDbContext, OrchestratorDbContextSeed>();
    }

    /// <summary>Where transcripts go and how long they are kept, as the deployment configured them (ADR013).</summary>
    /// <remarks>Replaces what <see cref="AddOrchestratorInfrastructure"/> registered.</remarks>
    public static IServiceCollection AddTranscripts(this IServiceCollection services, TranscriptsConfig config)
    {
        services.Replace(ServiceDescriptor.Singleton(new TranscriptRetention(config.Retention)));
        services.Replace(ServiceDescriptor.Singleton(config));
        services.Replace(ServiceDescriptor.Singleton<ITranscriptObjects>(config switch
        {
            { UsesS3: true } => new S3TranscriptObjects(config.S3),
            { UsesAzureBlob: true } => new AzureBlobTranscriptObjects(config.AzureBlob),
            _ => new FileTranscriptObjects(config.Directory)
        }));

        return services;
    }

    /// <summary>The installation's credentials, reconciled on every start, secrets held in memory (ADR018).</summary>
    /// <remarks>Replaces the empty set <see cref="AddOrchestratorInfrastructure"/> registered.</remarks>
    public static IServiceCollection AddInstallationCredentials(this IServiceCollection services, CredentialsConfig config) =>
        services.Replace(ServiceDescriptor.Singleton(config));

    /// <summary>How often a live placement is checked for drift, which the Worker's sweep is told (ADR005).</summary>
    /// <remarks>Replaces the Application's default, which checks nothing.</remarks>
    public static IServiceCollection AddDriftChecks(this IServiceCollection services, DriftConfig config) =>
        services.Replace(ServiceDescriptor.Singleton(new DriftCheckInterval(config.Interval)));

    /// <summary>How much of a documentation folder a read takes, and the language it is searched in (ADR021).</summary>
    /// <remarks>Replaces the Application's defaults.</remarks>
    public static IServiceCollection AddDocumentationLimits(this IServiceCollection services, DocumentationConfig config) =>
        services
            .Replace(ServiceDescriptor.Singleton(config.ToLimits()))
            .Replace(ServiceDescriptor.Singleton(new DocumentationSearchLanguage(config.SearchLanguage)));

    /// <summary>
    /// How long the audit trail keeps an entry, and how many entries of each entity it keeps whatever their age
    /// (ADR003).
    /// </summary>
    /// <remarks>Replaces the Application's default, which keeps everything.</remarks>
    public static IServiceCollection AddAuditRetention(this IServiceCollection services, AuditConfig config) =>
        services.Replace(ServiceDescriptor.Singleton(new AuditRetention(config.Retention, config.KeepPerEntity)));

    /// <summary>Where the platform's webhook events say they come from, and where their links lead (ADR020).</summary>
    /// <remarks>Replaces the Application's default, which knows no Portal.</remarks>
    public static IServiceCollection AddWebhookSource(this IServiceCollection services, WebhooksConfig config) =>
        services.Replace(ServiceDescriptor.Singleton(new WebhookSourceConfiguration(config.PortalOrigin)));

    public static IServiceCollection AddOrchestratorInfrastructure(this IServiceCollection services)
    {
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<OrchestratorDbContext>());
        services.AddScoped<IUnitOfWorkAccessor, UnitOfWorkAccessor>();

        // The same context, under the name the unit-of-work behaviour asks for when it announces what
        // moved. Scoped, so it is the instance that just committed rather than another one.
        services.AddScoped<IEntityActivitySource>(provider =>
            provider.GetRequiredService<OrchestratorDbContext>());

        // The same context again, because it is what loads the aggregate an edit expects a version of, and so
        // the one place the comparison can be made against the version as loaded (see ADR008).
        services.AddScoped<IExpectedConcurrencyToken>(provider => provider.GetRequiredService<OrchestratorDbContext>());

        // The same context once more: it writes the audit entries, so it is told whom they name for the commit.
        services.AddScoped<IAuditActor>(provider => provider.GetRequiredService<OrchestratorDbContext>());

        // Registered defensively: a handler recording an observation needs a clock, and the default
        // is the right one everywhere except a test that wants to control time.
        services.TryAddSingleton(TimeProvider.System);

        // ── Credentials ──
        //
        // The one component that can read a credential's secret. Singleton because the protector it wraps is derived
        // once from the key ring, and nothing here is per-request.
        services.TryAddSingleton<ICredentialProtector, CredentialProtector>();

        // Empty until the host hands over what the installation declares; a host started without the platform contract
        // has no installation credentials, which is a working answer.
        services.TryAddSingleton(new CredentialsConfig());
        services.TryAddSingleton<IInstallationCredentialSecrets, InstallationCredentialSecrets>();
        services.TryAddSingleton<CredentialSecrets>();
        services.TryAddSingleton<INotificationChannelResolver, NotificationChannelResolver>();

        // Scoped like the session broker beside it, and for the same reason: issuing calls out — to GitHub, for an
        // app's installation token — and that call belongs to the request that asked.
        //
        // Without the host's standard retries. Minting a token is not idempotent, and retried with backoff a GitHub
        // that answers 500 held each issue past the worker's own timeout — which retried the whole issue, four times
        // over, and never let the broker reach its fallback. One attempt, bounded; the broker decides what next.
        // EXTEXP0001: removing the defaults is marked for evaluation, and it is the only way to take them off one
        // client while every other keeps them.
#pragma warning disable EXTEXP0001
        services.AddHttpClient(CredentialBroker.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .RemoveAllResilienceHandlers();

        // Asked while somebody waits — a check, a channel being added — so brief, and answered once.
        services.AddHttpClient(SlackApi.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
            .RemoveAllResilienceHandlers();
        services.AddHttpClient(TeamsApi.ConnectorClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
            .RemoveAllResilienceHandlers();
        services.AddHttpClient(TeamsApi.GraphClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
            .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

        // The broker by its own type too, for the Teams directory: the Graph token it asks with is no use the
        // Application has a port for (see TeamsDirectoryReader).
        services.AddScoped<CredentialBroker>();
        services.AddScoped<ICredentialBroker>(provider => provider.GetRequiredService<CredentialBroker>());
        services.AddSingleton<IGoogleIdentity, ApplicationDefaultGoogleIdentity>();
        services.AddScoped<GoogleTokens>();
        services.AddScoped<AksAccess>();
        services.AddScoped<ISlackWorkspaceReader, SlackWorkspaceReader>();
        services.AddScoped<ITeamsDirectoryReader, TeamsDirectoryReader>();

        // Scoped rather than singleton: issuing a session makes a network call to STS, and holding one
        // client for the lifetime of the process would pin it to whichever account was assumed first.
        services.AddScoped<IExecutionTargetSessionBroker, ExecutionTargetSessionBroker>();

        // ── Tool releases ──
        //
        // A publisher's index, read whole and kept for an hour: a release is cut a few times a year, and the
        // form that asks is opened far more often than that. The host's standard retries stay on this client —
        // reading an index is idempotent, which is the case they exist for. Singleton because the cache is the
        // point, and the client factory it holds is one.
        services.AddHttpClient(ToolReleaseCatalog.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            // So a publisher whose index is read too often can tell who reads it.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Lembos-Orchestrator");
        });
        services.AddMemoryCache();
        services.AddSingleton<IToolReleaseCatalog, ToolReleaseCatalog>();

        // ── Write side ──
        services.AddScoped<IBusinessDomainRepository, BusinessDomainRepository>();
        services.AddScoped<ISoftwareSystemRepository, SoftwareSystemRepository>();
        services.AddScoped<IComponentRepository, ComponentRepository>();
        services.AddScoped<IResourceRepository, ResourceRepository>();
        services.AddScoped<IApiRepository, ApiRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IServiceAccountRepository, ServiceAccountRepository>();
        services.AddScoped<IGroupRepository, GroupRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<INotificationDestinationRepository, NotificationDestinationRepository>();
        services.AddScoped<INotificationDeliveryRepository, NotificationDeliveryRepository>();
        services.AddScoped<INotificationAudienceResolver, NotificationAudienceResolver>();
        services.AddScoped<IWebhookRepository, WebhookRepository>();
        services.AddScoped<IWebhookDeliveryRepository, WebhookDeliveryRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IBlueprintRepository, BlueprintRepository>();
        services.AddScoped<IArtifactRepository, ArtifactRepository>();
        services.AddScoped<IExecutionTargetRepository, ExecutionTargetRepository>();
        services.AddScoped<ICredentialRepository, CredentialRepository>();
        services.AddScoped<ISourceInterfaceRepository, SourceInterfaceRepository>();
        services.AddScoped<ISourceInterfaceReader>(provider => provider.GetRequiredService<ISourceInterfaceRepository>());
        services.AddScoped<IDocumentationRepository, DocumentationRepository>();
        services.AddScoped<IDocumentationReader>(provider => provider.GetRequiredService<IDocumentationRepository>());
        services.AddScoped<IEnvironmentRepository, EnvironmentRepository>();
        services.AddScoped<IInstanceSpecRepository, InstanceSpecRepository>();
        services.AddScoped<IEnvironmentInstanceRepository, EnvironmentInstanceRepository>();
        services.AddScoped<IWorkloadInstanceRepository, WorkloadInstanceRepository>();
        services.AddScoped<IStateFileRepository, StateFileRepository>();
        services.AddScoped<IWorkflowRepository, WorkflowRepository>();
        services.AddScoped<IGroupExecutionRepository, GroupExecutionRepository>();

        // ── Transcripts ──
        //
        // On disk under the default configuration, so a host composes with nothing more; AddTranscripts says where,
        // or names a bucket (ADR013). The protector is a singleton like the credential protectors beside it, derived
        // once from the same key ring.
        services.TryAddSingleton<TranscriptProtector>();
        services.TryAddSingleton(new TranscriptsConfig());
        services.TryAddSingleton<ITranscriptObjects>(provider =>
            new FileTranscriptObjects(provider.GetRequiredService<TranscriptsConfig>().Directory));
        services.TryAddScoped<ITranscriptStore, TranscriptStore>();

        // A documentation snapshot's pages and images are kept beside the transcripts, in the same store (ADR013).
        services.TryAddScoped<IDocumentationStore, DocumentationStore>();
        services.TryAddScoped<IDocumentationPages, DocumentationPages>();
        services.TryAddScoped<IDocumentationPageReader, DocumentationPageReader>();
        services.TryAddScoped<IDocumentationIndex, DocumentationIndex>();
        services.TryAddScoped<IDocumentationSearch, DocumentationSearch>();

        // ── State the platform keeps ──
        // Its bytes beside the transcripts, encrypted under a purpose of their own; access to it a token under another
        // (ADR012).
        services.TryAddSingleton<IStateObjectStore, StateObjectStore>();
        services.TryAddSingleton<IStateAccessTokenIssuer, StateAccessTokenIssuer>();
        services.AddScoped<IPolicyRepository, PolicyRepository>();
        services.AddScoped<IPlacementRuleRepository, PlacementRuleRepository>();

        // ── Aggregate readers ──
        // The read half of a repository, for a query that has to ask the aggregate itself (ADR008). Resolved
        // to the same scoped instance, so a command that reads through one and writes through the other
        // shares one change tracker rather than loading the aggregate twice.
        services.AddScoped<ISoftwareSystemReader>(provider => provider.GetRequiredService<ISoftwareSystemRepository>());
        services.AddScoped<IComponentReader>(provider => provider.GetRequiredService<IComponentRepository>());
        services.AddScoped<IResourceReader>(provider => provider.GetRequiredService<IResourceRepository>());
        services.AddScoped<IApiReader>(provider => provider.GetRequiredService<IApiRepository>());
        services.AddScoped<IGroupReader>(provider => provider.GetRequiredService<IGroupRepository>());
        services.AddScoped<IBlueprintReader>(provider => provider.GetRequiredService<IBlueprintRepository>());
        services.AddScoped<IExecutionTargetReader>(provider => provider.GetRequiredService<IExecutionTargetRepository>());
        services.AddScoped<ICredentialReader>(provider => provider.GetRequiredService<ICredentialRepository>());
        services.AddScoped<IEnvironmentReader>(provider => provider.GetRequiredService<IEnvironmentRepository>());
        services.AddScoped<IInstanceSpecReader>(provider => provider.GetRequiredService<IInstanceSpecRepository>());
        services.AddScoped<IPolicyReader>(provider => provider.GetRequiredService<IPolicyRepository>());
        services.AddScoped<IEnvironmentInstanceReader>(provider => provider.GetRequiredService<IEnvironmentInstanceRepository>());
        services.AddScoped<IWorkloadInstanceReader>(provider => provider.GetRequiredService<IWorkloadInstanceRepository>());
        services.AddScoped<IStateFileReader>(provider => provider.GetRequiredService<IStateFileRepository>());
        services.AddScoped<IPlacementRuleReader>(provider => provider.GetRequiredService<IPlacementRuleRepository>());
        services.AddScoped<IArtifactReader>(provider => provider.GetRequiredService<IArtifactRepository>());
        services.AddScoped<IWebhookReader>(provider => provider.GetRequiredService<IWebhookRepository>());
        services.AddScoped<IWorkflowReader>(provider => provider.GetRequiredService<IWorkflowRepository>());
        services.AddScoped<IGroupExecutionReader>(provider => provider.GetRequiredService<IGroupExecutionRepository>());

        // ── Read side ──
        services.AddScoped<IBusinessDomainReadStore, BusinessDomainReadStore>();
        services.AddScoped<ISoftwareSystemReadStore, SoftwareSystemReadStore>();
        services.AddScoped<IComponentReadStore, ComponentReadStore>();
        services.AddScoped<IResourceReadStore, ResourceReadStore>();
        services.AddScoped<IApiReadStore, ApiReadStore>();
        services.AddScoped<IDocumentationReadStore, DocumentationReadStore>();
        services.AddScoped<IUserReadStore, UserReadStore>();
        services.AddScoped<IServiceAccountReadStore, ServiceAccountReadStore>();
        services.AddScoped<IGroupReadStore, GroupReadStore>();
        services.AddScoped<IRoleReadStore, RoleReadStore>();
        services.AddScoped<INotificationReadStore, NotificationReadStore>();
        services.AddScoped<INotificationSettingsReadStore, NotificationSettingsReadStore>();
        services.AddScoped<INotificationDeliveryReadStore, NotificationDeliveryReadStore>();
        services.AddScoped<IWebhookReadStore, WebhookReadStore>();
        services.AddScoped<IGroupExecutionReadStore, GroupExecutionReadStore>();
        services.AddScoped<IWorkflowReadStore, WorkflowReadStore>();
        services.AddScoped<IBlueprintReadStore, BlueprintReadStore>();
        services.AddScoped<IArtifactReadStore, ArtifactReadStore>();
        services.AddScoped<IExecutionTargetReadStore, ExecutionTargetReadStore>();
        services.AddScoped<ICredentialReadStore, CredentialReadStore>();
        services.AddScoped<IEnvironmentReadStore, EnvironmentReadStore>();
        services.AddScoped<IInstanceSpecReadStore, InstanceSpecReadStore>();
        services.AddScoped<IEnvironmentInstanceReadStore, EnvironmentInstanceReadStore>();
        services.AddScoped<IWorkloadInstanceReadStore, WorkloadInstanceReadStore>();
        services.AddScoped<IStateFileReadStore, StateFileReadStore>();
        services.AddScoped<IPolicyReadStore, PolicyReadStore>();
        services.AddScoped<IPlacementRuleReadStore, PlacementRuleReadStore>();
        services.AddScoped<IAuditLogReadStore, AuditLogReadStore>();

        // The dependency edges from the target's end. Not an aggregate's read model: an edge is written on
        // the dependent, and this reads every dependent's declaration for the targets asked about.
        services.AddScoped<ICatalogDependentReadStore, CatalogDependentReadStore>();

        // Not an aggregate's read model: the answer to "what does this principal reach" spans both kinds of
        // principal and belongs to neither. See IPrincipalReachStore for why it is one query rather than a
        // composition of the two.
        services.AddScoped<IPrincipalReachStore, PrincipalReachStore>();
        services.AddScoped<IRefusalNames, RefusalNames>();

        return services;
    }
}

/// <summary>Hands the pipeline the ambient unit of work without the Application layer naming a DbContext.</summary>
internal sealed class UnitOfWorkAccessor(OrchestratorDbContext context) : IUnitOfWorkAccessor
{
    public IUnitOfWork UnitOfWork => context;
}
