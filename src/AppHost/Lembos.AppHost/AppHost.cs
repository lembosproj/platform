using System.Globalization;
using Lembos.AppHost.Extensions;
using Lembos.AppHost.Platform;
using Lembos.AppHost.Secrets;
using Lembos.Core.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

// `platform-schema export --output <path>` writes the platform contract's JSON schema and exits, the way the
// Orchestrator's `schema export` writes the GraphQL schema. Decided before the builder exists because nothing
// else is wanted on that path: no resources, no dashboard, no secrets made.
if (PlatformValuesSchema.TryExport(args, out var exportExitCode))
    return exportExitCode;

var builder = DistributedApplication.CreateBuilder(args);

// ── The platform contract ──
// PlatformConfig holds every decision that spans more than one component — the user-management mode, the
// bootstrap administrator, the directory's cadence and guard thresholds, which integrations are on — as
// defaults any configuration source can override under `platform:`. Loading it validates it, makes every
// secret the platform needs exist in user secrets — with the tool the setup image runs, so a key is made the
// same way here and in a cluster — and declares the secret parameters each enabled integration requires, so
// a missing credential is named here rather than surfacing as a resolution failure nobody can trace.
var platform = PlatformConfiguration.Load(builder);

// Client secrets: the value the Identity Server registers and the value the client authenticates with are
// the same string without either being committed.
var orchestratorClientSecret = builder.AddSecretParameter("orchestrator-client-secret");
var portalClientSecret = builder.AddSecretParameter("portal-client-secret");
var temporalUiClientSecret = builder.AddSecretParameter("temporal-ui-client-secret");

// Machine credentials: a key pair per declared account, minted by the setup tool. The private half goes to
// the Worker, which signs its token requests with it; the public half, derived from it, goes to the Identity
// Server, which therefore holds no secret for these accounts at all. The client id and everything else about
// the registration lives in Core; only the keys are a deployment concern.
IResourceBuilder<ParameterResource> PrivateKeyOf(BuiltInServiceAccount account) =>
    builder.AddSecretParameter(LocalSetupSpec.PrivateKeyParameter(account.ClientId));

IResourceBuilder<ParameterResource> PublicKeyOf(BuiltInServiceAccount account) =>
    builder.AddSetupParameter(LocalSetupSpec.PublicKeyParameter(account.ClientId));

var directorySynchronizerPrivateKey = PrivateKeyOf(BuiltInServiceAccounts.DirectorySynchronizer);
var executionAgentPrivateKey = PrivateKeyOf(BuiltInServiceAccounts.ExecutionAgent);
var notifierPrivateKey = PrivateKeyOf(BuiltInServiceAccounts.Notifier);
var driftReconcilerPrivateKey = PrivateKeyOf(BuiltInServiceAccounts.DriftReconciler);

// MailPit. The tag is pinned here rather than left to the toolkit's default because the chart in
// lembosproj/deploy promises to run the same version: a default that moves with a package upgrade would break
// that promise without any file in either repository changing.
var smtp = builder.AddMailPit("smtp", httpPort: 8025, smtpPort: 1025)
    .WithImageTag("v1.22.3")
    .WithUrlForEndpoint("smtp", cfg => cfg.DisplayText = "smtp")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithDisplayOrder(1)
    .WithTags("dependencies");
platform.Gateway.PublishEndpoint(PlatformComponents.Mail, smtp, "http");

// webhook-tester, what MailPit is for mail but for webhooks: the sample's webhook posts to a session of its own here,
// and every request it receives, headers and signature included, is on the session's page. Pinned for the reason
// MailPit is. Sessions are created by the first request to their id, so the seeded webhook needs nothing set up first,
// and kept in memory, so a reset starts empty.
const string webhookTesterSession = "4e6f7274-6877-4964-a000-776562686f6f";

var webhookTester = builder.AddContainer("webhook-tester", "ghcr.io/tarampampam/webhook-tester", "2.3.0")
    .WithHttpEndpoint(targetPort: 8080, name: "http")
    .WithEnvironment("AUTO_CREATE_SESSIONS", "true")
    .WithHttpHealthCheck("/healthz", endpointName: "http")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithDisplayOrder(2)
    .WithTags("dependencies");
platform.Gateway.PublishEndpoint(PlatformComponents.Webhooks, webhookTester, "http", keepsHost: true);

// Its origin through the gateway, which the Worker reaches as it reaches Identity's; its own endpoint, on localhost,
// when the gateway is off.
var webhookTesterOrigin = platform.Gateway.PublicOrigin(PlatformComponents.Webhooks) is { } webhooksOrigin
    ? ReferenceExpression.Create($"{webhooksOrigin}")
    : ReferenceExpression.Create($"{webhookTester.GetEndpoint("http")}");

// Postgres, at the version the chart runs, so what the integration suite proves is what ships
// (docs/compatibility.md). Left to Aspire, it followed Aspire's own default up a major nobody had chosen.
var postgres = builder.AddPostgres("postgres", password: builder.AddSecretParameter("postgres-password"))
    .WithImageTag("17.6")
    .WithUrlForEndpoint("tcp", cfg => cfg.DisplayText = "tcp")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithDisplayOrder(3)
    .WithTags("dependencies");

// One database per service, not one schema per service. Each service is the only writer of its own data
// (ADR002), and a shared database is how that stops being true — a join is easier to write than a workflow.
var orchestratorDb = postgres.AddDatabase("orchestrator-db")
    .WithDisplayOrder(4)
    .WithTags("dependencies");
var identityDb = postgres.AddDatabase("identity-db")
    .WithDisplayOrder(5)
    .WithTags("dependencies");

// Cache, at the chart's version for the same reason.
var redis = builder.AddRedis("cache", password: builder.AddSecretParameter("cache-password"))
    .WithImageTag("8.2")
    .WithIconName("BoxMultiple", IconVariant.Regular)
    .WithUrlForEndpoint("tcp", cfg => cfg.DisplayText = "tcp")
    .WithUrlForEndpoint("secondary", cfg => cfg.DisplayText = "secondary")
    .WithLifetime(ContainerLifetime.Persistent)
    .WithDisplayOrder(6)
    .WithTags("dependencies");

// Temporal, behind mutual TLS as the chart runs it (ADR009): the frontend serves the certificate the setup tool
// issued and accepts only callers presenting the one it issued beside it — the services, the web UI, the namespace
// check below. The CA and the certificates are not secrets; the keys are.
var temporalTls = new TemporalTls(
    CaCertificate: builder.AddSetupParameter(LocalSetupSpec.Temporal.CaCertificate),
    ServerCertificate: builder.AddSetupParameter(LocalSetupSpec.Temporal.ServerCertificate),
    ServerPrivateKey: builder.AddSecretParameter(LocalSetupSpec.Temporal.ServerPrivateKey),
    ClientCertificate: builder.AddSetupParameter(LocalSetupSpec.Temporal.ClientCertificate),
    ClientPrivateKey: builder.AddSecretParameter(LocalSetupSpec.Temporal.ClientPrivateKey));

IResourceBuilder<ContainerResource>? temporalWebUi = null;

var temporal = builder.AddTemporal("temporal", temporalTls)
    .WithLifetime(ContainerLifetime.Persistent)
    .WithReference(postgres)
    .WaitFor(postgres)
    .WithUrlForEndpoint("grpc", cfg => cfg.DisplayText = "grpc")
    .WithUi(temporalTls, temporalUi =>
    {
        temporalWebUi = temporalUi;
        temporalUi.WithIconName("WebAsset", IconVariant.Regular)
            .WithDisplayOrder(8)
            .WithTags("dependencies");
        // Not waited for by the gateway: the UI signs people in through Identity at its public origin, so it is
        // the one published thing that waits for the gateway instead — see below.
        platform.Gateway.PublishEndpoint(PlatformComponents.TemporalUi, temporalUi, "http", waitForIt: false);
    })
    .WithDisplayOrder(7)
    .WithTags("dependencies");

// What a Temporal client presents, to each service that is one.
void AsTemporalCaller(ResourceBuilder.AppSettingsBuilder settings) =>
    settings.AddSection("Temporal", connection =>
    {
        connection.Add("ServerCaCertificatePem", temporalTls.CaCertificate);
        connection.Add("ClientCertificatePem", temporalTls.ClientCertificate);
        connection.Add("ClientPrivateKeyPem", temporalTls.ClientPrivateKey);
    });

// ── Emulators ──
// Only the cloud the sample is seeded in, so a developer's run starts one emulator and not every one: none where the
// sample is off, or where it is built in a real Azure subscription. The integration suite names those it reaches
// itself under Emulators:Also, whatever is seeded.
HashSet<string> emulated = [.. builder.Configuration.GetSection("Emulators:Also").Get<string[]>() ?? []];

if (platform.SampleData is { Enabled: true } sampled
    && !(sampled.Cloud == SampleDataSection.AzureCloud && !string.IsNullOrWhiteSpace(sampled.Azure.SubscriptionId)))
{
    emulated.Add(sampled.Cloud);
}

// The host port the sample's services answer on, Floci's port 80.
const int SampleServicesPort = 4481;

// AWS Floci Emulator
var aws = !emulated.Contains(SampleDataSection.AwsCloud) ? null : builder.AddFlociAws("floci-aws", 4566)
    // Pinned, so a run builds the sample against the emulator it was checked with. From 2.6.0 the AWS provider reads the
    // landing zone's wildcard record back, which earlier 2.x releases broke (floci-io/floci#9145).
    .WithImageTag("2.8.0")
    .WithIconName("Cloud", IconVariant.Regular)
    .WithLifetime(ContainerLifetime.Persistent)
    .WithHttpsDeveloperCertificate()
    .WithDockerSocket()
    .WithUrlForEndpoint("aws", cfg => cfg.DisplayText = "aws")
    // The name the services reach it by, which the seeded accounts name too. Floci 2.x reads the first label of a name it
    // does not know as an S3 bucket — floci-aws-lembos — so without this every S3 call there was refused: no such bucket.
    .WithEnvironment("FLOCI_DNS_EXTRA_SUFFIXES", "floci-aws-lembos.dev.localhost")
    // Pods take addresses in their cluster's VPC, as with the VPC CNI on EKS. On k3s's own pod network a load balancer
    // reaches only NodePorts, and the sample's Ingresses are backed by ClusterIP Services, so none of them answered.
    .WithEnvironment("FLOCI_SERVICES_EKS_VPC_POD_NETWORK", "true")
    // Where the sample's services answer: an Ingress's load balancer listens on Floci's port 80 and picks the cluster by
    // host, such as http://order-api-default.sandbox.northwind.dev.localhost:4481. Not 4480, which the deploy
    // repository's lab publishes, so the two can run at once.
    .WithEndpoint(port: SampleServicesPort, targetPort: 80, name: "services-http", scheme: "http", isProxied: false)
    .WithSampleRole()
    .WithDisplayOrder(9)
    .WithTags("emulators");

// Azure Floci Emulator
var azure = !emulated.Contains(SampleDataSection.AzureCloud) ? null : builder.AddFlociAzure("floci-az", 4577)
    .WithIconName("Cloud", IconVariant.Regular)
    .WithLifetime(ContainerLifetime.Persistent)
    .WithHttpsDeveloperCertificate()
    .WithDockerSocket()
    .WithDisplayOrder(10)
    .WithTags("emulators");

// The UI on whichever emulator runs, showing the other where both do.
void FlociUi(IResourceBuilder<FlociUIContainerResource> flociUi)
{
    flociUi.WithIconName("WebAsset", IconVariant.Regular)
        .WithLifetime(ContainerLifetime.Persistent)
        .WithDisplayOrder(12)
        .WithTags("emulators");
    platform.Gateway.PublishEndpoint(PlatformComponents.FlociUi, flociUi, "http");
}

if (aws is not null)
{
    aws.WithFlociUI(flociUi =>
    {
        FlociUi(flociUi);

        if (azure is not null)
            flociUi.WithReference(azure);
    }, "floci-ui");
}
else
{
    azure?.WithFlociUI(FlociUi, "floci-ui");
}

// ── Identity ──
//
// Declared through the platform rather than through the builder, which is what gives it its public hostname,
// takes away the fixed port its launch profile names, and leaves TLS to the gateway.
//
// The internal listener below is the exception, and states a port rather than taking an allocated one:
// Identity refuses any admin request that did not arrive on it, so a port that moved every run would be a
// guard nothing could be configured against. It comes from the contract because those are two places that
// have to agree and cannot see each other — this declares the listener, and Identity checks arrivals
// against it.
var identity = platform.AddService<Projects.Lembos_Identity_Server>("identity")
    .WithIconName("Globe", IconVariant.Regular)
    .WithDisplayOrder(13)
    .WithTags("platform")
    // Internal:Port is not set here: it travels to Identity with the rest of the contract.
    .WithHttpsEndpoint(name: "internal", targetPort: platform.Identity.InternalPort, isProxied: false)
    .WithUrlForEndpoint("internal", cfg => cfg.DisplayText = "internal")
    .WithReference(identityDb)
    .WaitFor(identityDb)
    .WithReference(redis)
    .WaitFor(redis)
    .WithReference(temporal)
    .WaitFor(temporal)
    .WithAppSettings(settings =>
    {
        AsTemporalCaller(settings);

        settings.AddSection("OpenIdConnect", openIdConnect =>
        {
            openIdConnect.AddSection("Applications", applications =>
            {
                applications.AddSection("orchestrator", client => client.Add("Secret", orchestratorClientSecret));
                applications.AddSection("portal", client => client.Add("Secret", portalClientSecret));

                foreach (var account in BuiltInServiceAccounts.All)
                {
                    applications.AddSection(account.ClientId, client => client.Add("PublicKey", PublicKeyOf(account)));
                }
            });
            openIdConnect.Add("EncryptionKeyBase64", builder.AddSecretParameter("identity-encryption-key"));
            // The private half only: nothing validates a chain for a signing key.
            openIdConnect.Add("SigningPrivateKeyPem", builder.AddSecretParameter("identity-signing-private-key-pem"));
        });
        settings.AddSection("DataProtection", dataProtection => dataProtection.AddKeyPair(builder, "identity-dataprotection"));
    });

// Where the tools do their work on disk, and where the Orchestrator keeps step transcripts. Under the
// repository rather than the system temp directory, so a plan's rendered root, its fetched module and its saved
// plan file are somewhere a developer can open while the work is still going — which is most of what debugging a
// failed plan is.
// Ignored by git; the toolchain and provider caches sit beside it so they survive a restart. Found by
// walking up to the solution file rather than counted up to: a count was right until this project moved one
// folder deeper, after which it pointed the workspace at src/.lembos and nothing said so.
//
// LocalWorkspace moves it, for the integration suite: its Worker is a second one, and two Workers sharing a
// workspace share a provider cache and a work directory whose sweeps and caches neither knows the other uses.
var localWorkspace = builder.Configuration["LocalWorkspace"] is { Length: > 0 } elsewhere
    ? Path.GetFullPath(elsewhere)
    : Path.Combine(RepositoryRoot(builder.AppHostDirectory), ".lembos");

// ── Orchestrator ──
//
// Its internal listener states its port, as Identity's does, and for the same reason: the
// Orchestrator serves the internal schema only on the port it is told, so the two have to agree. Never published.
var orchestrator = platform.AddService<Projects.Lembos_Orchestrator_Api>("orchestrator")
    .WithIconName("Globe", IconVariant.Regular)
    .WithDisplayOrder(14)
    .WithTags("platform")
    // Internal:Port is not set here: it travels to the Orchestrator with the rest of the contract.
    .WithHttpsEndpoint(name: "internal", targetPort: platform.Orchestrator.InternalPort, isProxied: false)
    .WithUrlForEndpoint("internal", cfg => cfg.DisplayText = "internal")
    .WithReference(orchestratorDb)
    .WaitFor(orchestratorDb)
    // Not for cache and not for state: the schema's subscription transport publishes a running
    // provisioning's transcript over it, so a subscriber reaches the topic whichever replica produced it.
    .WithReference(redis)
    .WaitFor(redis)
    .WithReference(identity)
    .WaitFor(identity)
    .WithReference(temporal)
    .WaitFor(temporal)
    .WithEmulators(aws, azure)
    // Its relay credential is checked as the Orchestrator starts, so the mail catcher is up before it.
    .WaitFor(smtp)
    .WithAppSettings(settings =>
    {
        AsTemporalCaller(settings);

        settings.AddSection("Identity", identitySection =>
        {
            identitySection.Add("Url", platform.Gateway.OriginOf("identity", identity));
            identitySection.Add("ClientSecret", orchestratorClientSecret);
        });

        // A third certificate, and a third thing no deployment should be able to conflate: this ring
        // protects the credential material of every connected execution target — the keys the platform
        // uses to reach an organization's cloud accounts. Losing it means every one of them has to be
        // entered again, which is why it is generated once and kept rather than per run.
        settings.AddSection("DataProtection", dataProtection =>
            dataProtection.AddKeyPair(builder, "orchestrator-dataprotection"));

        // Step transcripts, on disk beside the Worker's workspace (ADR013): somewhere that survives a restart,
        // and that a developer can look in. Absolute, for the reason the workspace's paths are.
        settings.AddSection("Transcripts", transcripts =>
            transcripts.Add("Directory", Path.GetFullPath(Path.Combine(localWorkspace, "transcripts"))));

        // MailPit as the relay the platform's mail leaves through, declared as a deployment's relay is — a credential
        // the broker issues for each message (ADR019) — unless the local configuration names one of its own. In clear
        // and without a login: a catcher on this machine. Marked as notifying too, so email is offered.
        if (!platform.DeclaresMailRelay)
        {
            settings.AddSection("Credentials", credentials => credentials.AddSection("Installation", installation =>
                installation.AddSection("mailpit", mailpit =>
                {
                    mailpit.Add("Type", "SmtpRelay");
                    mailpit.Add("Description", "The mail catcher a developer's platform sends through.");
                    mailpit.Add("Url", ReferenceExpression.Create(
                        $"smtp://{smtp.GetEndpoint("smtp").Property(EndpointProperty.HostAndPort)}"));
                    mailpit.Add("Security", "None");
                    mailpit.Add("Mail", "true");
                    mailpit.Add("Notifications", "true");
                })));
        }
    });

// ── MCP server ──
// What a person's AI tool connects to (ADR009). It holds the AI Agent Runner's key, which acts only for a person who
// agreed, and no data of its own.
var mcp = platform.AddService<Projects.Lembos_Mcp_Server>("mcp")
    .WithIconName("Bot", IconVariant.Regular)
    .WithDisplayOrder(17)
    .WithTags("platform")
    .WithReference(identity)
    .WaitFor(identity)
    .WithReference(orchestrator)
    .WaitFor(orchestrator);

mcp.WithAppSettings(settings =>
{
    settings.AddSection("Mcp", mcpSection => mcpSection.Add("Url", platform.Gateway.OriginOf("mcp", mcp)));
    settings.AddSection("Identity", identitySection =>
    {
        identitySection.Add("Url", platform.Gateway.OriginOf("identity", identity));
        identitySection.Add("AgentRunnerPrivateKey", PrivateKeyOf(BuiltInServiceAccounts.AgentRunner));
    });
});

// ── Portal ──
// An OAuth client of Identity and a caller of the Orchestrator. It owns no database.
var portal = platform.AddService<Projects.Lembos_Portal_WebApp>("portal")
    .WithIconName("WebAsset", IconVariant.Regular)
    .WithDisplayOrder(15)
    .WithTags("platform")
    .WithReference(redis)
    .WaitFor(redis)
    .WithReference(identity)
    .WaitFor(identity)
    .WithReference(orchestrator)
    .WaitFor(orchestrator)
    .WithAppSettings(settings =>
    {
        settings.AddSection("Identity", identitySection =>
        {
            identitySection.Add("Url", platform.Gateway.OriginOf("identity", identity));
            identitySection.Add("ClientSecret", portalClientSecret);

            // The one machine identity the Portal holds: the watcher its pages keep up through. A key like
            // the Worker's accounts', not a secret, for the same reason.
            identitySection.Add("WatcherPrivateKey", PrivateKeyOf(BuiltInServiceAccounts.PortalWatcher));
        });

        // Where a person's own tools reach the API, which the API page shows them. The Portal itself calls the
        // Orchestrator by service discovery; this is the address a script outside the platform uses.
        settings.AddSection("PlatformServices", services =>
        {
            services.Add("OrchestratorPublic", platform.Gateway.OriginOf("orchestrator", orchestrator));
            services.Add("McpPublic", platform.Gateway.OriginOf("mcp", mcp));
        });

        // Its own certificate, not Identity's. The two key rings protect different things in different
        // stores and there is no operation that needs one to read the other — sharing one would only mean a
        // single loss taking both down, and a single leak opening both.
        settings.AddSection("DataProtection", dataProtection =>
            dataProtection.AddKeyPair(builder, "portal-dataprotection"));
    });

// ── Worker ──
_ = platform.AddService<Projects.Lembos_Platform_Worker>("worker")
    .WithIconName("SettingsCogMultiple", IconVariant.Regular)
    .WithDisplayOrder(16)
    .WithTags("platform")
    .WithUrlForEndpoint("http", cfg => cfg.DisplayText = "-")
    .WithReference(temporal)
    .WaitFor(temporal)
    .WithEmulators(aws, azure)
    .WithReference(identity)
    .WaitFor(identity)
    .WithReference(orchestrator)
    .WaitFor(orchestrator)
    // One process, not a fleet of them. Five replicas were sharing one toolchain directory and one
    // provider cache, and both of those are single-writer: two of them unzipping terraform into the same
    // path leaves a half-written binary, which surfaces as an exec-format error, a provider that fails its
    // handshake, or a checksum that no longer matches the lock file — three unrelated-looking failures from
    // one race. Nothing in a deployment shares those directories, because a worker instance is a container
    // with its own filesystem, so the replicas were emulating a topology that does not exist.
    //
    // Throughput comes from Tools:Workspace:MaxConcurrentSteps instead: several tool steps inside one
    // process, where the caches keep the single writer they were written for.
    .WithReplicas(1)
    .WithAppSettings(settings =>
    {
        AsTemporalCaller(settings);

        settings.AddSection("Identity", identitySection =>
        {
            identitySection.Add("Url", platform.Gateway.OriginOf("identity", identity));
            identitySection.AddSection("Keys", keys =>
            {
                keys.Add(BuiltInServiceAccounts.DirectorySynchronizer.ClientId, directorySynchronizerPrivateKey);

                // The seat that executes runs, and the only one whose role can turn a stored
                // credential into a usable one. A separate key from the synchronizer's because they are
                // separate authorities: sharing one would make "which of them acted" unanswerable.
                keys.Add(BuiltInServiceAccounts.ExecutionAgent.ClientId, executionAgentPrivateKey);

                // The seat that sends notifications: it can tell somebody something, and nothing else.
                keys.Add(BuiltInServiceAccounts.Notifier.ClientId, notifierPrivateKey);

                // The seat that notices drift: it asks for drift checks, and holds nothing that changes what is asked for.
                keys.Add(BuiltInServiceAccounts.DriftReconciler.ClientId, driftReconcilerPrivateKey);
            });
        });

        // Links lead into the Portal at its public origin. The relay is the Orchestrator's to issue, MailPit's here.
        settings.AddSection("Notifications", notifications =>
            notifications.Add("PortalUrl", platform.Gateway.OriginOf("portal", portal)));

        settings.AddSection("Tools", tools =>
            tools.AddSection("Workspace", workspace =>
            {
                // Absolute, because the worker refuses a relative path: it would resolve against whatever
                // directory the process was started from, which is not the same place under the app host
                // as it is in a container.
                workspace.Add("WorkDirectory",
                    Path.GetFullPath(Path.Combine(localWorkspace, "work")));
                workspace.Add("ToolchainDirectory",
                    Path.GetFullPath(Path.Combine(localWorkspace, "toolchain")));
                workspace.Add("PluginCacheDirectory",
                    Path.GetFullPath(Path.Combine(localWorkspace, "providers")));
            }));
    });

// The origins a browser may call the Orchestrator from. Distributed here for the first time: this setting
// only ever reached Identity, so the API ran on the "nothing was configured" branch — which used to mean any
// origin at all. Stated after the Portal is declared, because it is the Portal's origin that belongs in it.
orchestrator.WithAppSettings(settings =>
{
    settings.AddSection("Cors", cors =>
        cors.Add("AllowedOrigins", platform.Gateway.OriginOf("portal", portal)));

    // Every webhook event says it comes from the Portal, and links into it (ADR020) — the origin the Worker's
    // notification links lead into too.
    settings.AddSection("Webhooks", webhooks =>
        webhooks.Add("PortalUrl", platform.Gateway.OriginOf("portal", portal)));

    // Where the sample's webhook posts: a session of its own on the webhook catcher. And the role the sample's AWS
    // accounts are reached as, which the emulator holds once it is ready.
    settings.AddSection("SampleData", sample =>
    {
        sample.Add("WebhookTesterUrl", ReferenceExpression.Create($"{webhookTesterOrigin}/{webhookTesterSession}"));
        if (aws is not null)
        {
            sample.Add("EmulatorRoleArn", SampleAwsRole.Arn);

            // Its services under dev.localhost, which a browser sends to this machine, on the port above. Platform
            // config that names either keeps its own.
            if (platform.SampleData.IngressDomain is not { Length: > 0 })
                sample.Add("IngressDomain", "dev.localhost");
            if (platform.SampleData.IngressPort is null)
                sample.Add("IngressPort", SampleServicesPort.ToString(CultureInfo.InvariantCulture));
        }
    });
});

identity.WithAppSettings(settings =>
{
    settings.Add("DetailedErrors", builder.Environment.IsDevelopment().ToString());
    // ReferenceExpression, not an interpolated string. The two endpoints have to survive as references
    // until the app host allocates them; interpolating them directly stringifies the reference type itself,
    // which is what this line used to do — so this server has been running with two nonsense origins in its
    // allow-list for as long as the setting has existed.
    settings.AddSection("Cors", cors =>
        cors.Add(
            "AllowedOrigins",
            ReferenceExpression.Create(
                $"{platform.Gateway.OriginOf("portal", portal)};"
                + $"{platform.Gateway.OriginOf("orchestrator", orchestrator)}")));
    settings.AddSection("OpenIdConnect", openIdConnect =>
    {
        openIdConnect.Add("Issuer", platform.Gateway.OriginOf("identity", identity));

        openIdConnect.AddSection("Applications", applications =>
        {
            applications.AddSection("portal", client =>
                client.Add("BaseUrl", platform.Gateway.OriginOf("portal", portal)));
            applications.AddSection("orchestrator", client =>
                client.Add("BaseUrl", platform.Gateway.OriginOf("orchestrator", orchestrator)));
            applications.AddSection("lembos-mcp", client =>
                client.Add("BaseUrl", platform.Gateway.OriginOf("mcp", mcp)));
        });
    });
});

// ── Temporal's web UI, behind Identity ──
// The UI authenticates and never authorizes, so Identity decides who gets in: the temporal-ui registration
// requires the Administrator role, and anyone else is refused before a code is issued. Only behind the gateway,
// which is what gives the UI an origin to be redirected back to and Identity an issuer the UI's container can
// reach — a hostname that resolves, inside the container, to the machine the gateway listens on.
if (platform.Gateway.PublicOrigin(PlatformComponents.TemporalUi) is { } temporalUiOrigin
    && platform.Gateway.PublicOrigin(PlatformComponents.Identity) is { } identityOrigin
    && platform.Gateway.HostName(PlatformComponents.Identity) is { } identityHost
    && temporalWebUi is not null)
{
    identity.WithAppSettings(settings =>
        settings.AddSection("OpenIdConnect", openIdConnect =>
            openIdConnect.AddSection("Applications", applications =>
                applications.AddSection("temporal-ui", client =>
                {
                    client.Add("BaseUrl", temporalUiOrigin);
                    client.Add("Secret", temporalUiClientSecret);
                }))));

    temporalWebUi
        .WithEnvironment("TEMPORAL_AUTH_ENABLED", "true")
        // With the slash: the UI compares it to the issuer the discovery document states, character for character.
        .WithEnvironment("TEMPORAL_AUTH_PROVIDER_URL", $"{identityOrigin}/")
        .WithEnvironment("TEMPORAL_AUTH_CLIENT_ID", "temporal-ui")
        .WithEnvironment("TEMPORAL_AUTH_CLIENT_SECRET", temporalUiClientSecret)
        .WithEnvironment("TEMPORAL_AUTH_CALLBACK_URL", $"{temporalUiOrigin}/auth/sso/callback")
        // Its own origin, the one place it will send a person back to after signing in.
        .WithEnvironment("TEMPORAL_CORS_ORIGINS", temporalUiOrigin)
        .WithEnvironment("TEMPORAL_AUTH_SCOPES", "openid,profile,email")
        .WithEnvironment("TEMPORAL_AUTH_LABEL", "Lembos")
        // Straight to Identity: the UI's own sign-in page would only offer the one button.
        .WithEnvironment("TEMPORAL_AUTH_REDIRECT_TO_PROVIDER", "true")
        .WithContainerRuntimeArgs("--add-host", $"{identityHost}:host-gateway");

    // The UI reads Identity's discovery document as it starts, so it starts once the gateway answers for Identity.
    platform.Gateway.IsWaitedForBy(temporalWebUi);
}

builder.Build().Run();
return 0;

static string RepositoryRoot(string start)
{
    for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
            return directory.FullName;
    }

    throw new InvalidOperationException($"Lembos.slnx was not found above {start}; the run workspace sits beside it.");
}
