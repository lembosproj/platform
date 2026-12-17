using Lembos.Orchestrator.Api;
using Lembos.Orchestrator.Api.Configuration;
using Lembos.Orchestrator.Application;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Webhooks.Events;
using Lembos.Orchestrator.GraphQL;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Docs;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Persistence.Seeding;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Lembos.ServiceDefaults;
using Lembos.ServiceDefaults.Api.Auth;
using Lembos.ServiceDefaults.Api.Errors;
using Lembos.ServiceDefaults.Data;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OrchestratorGraphQL = Lembos.Orchestrator.GraphQL.DependencyInjection;

// `event-schemas export --output <directory>` writes the webhook event catalog's JSON schemas and exits, before anything
// is composed: the records are the whole input, and composing the host would ask for configuration it never uses.
if (WebhookEventSchemas.TryExport(args, out var eventSchemasExit))
    return eventSchemasExit;

var builder = WebApplication.CreateBuilder(args);

// ── Platform defaults ──
// Two sources, both named here because a source nobody subscribes to records nothing — it would produce
// null activities and look like a service that never does anything.
//
// The Application's covers what a request did; the schema's covers the request arriving at all. They are not
// redundant: a field refused by @authorize never dispatches, so the pipeline behavior never runs, and a
// refusal is the outcome ADR008 says is most worth recording.
builder.AddServiceDefaults(
    OrchestratorTelemetry.SourceName,
    OrchestratorGraphQL.ActivitySourceName);

// ── Configuration ──
// Everything this API reads, bound and checked in one pass before anything is composed against it. Each
// section is registered as it is bound, so nothing below reaches for IConfiguration again.
//
// One pass rather than one per section, because they are typically misconfigured together — a deployment
// that forgot one block usually forgot its neighbour, and finding that out one restart at a time costs a
// morning when every restart brings a database up first.
var config = builder.AddOrchestratorConfiguration();

builder.AddHeadersForwarding();
builder.Services.AddDefaultCors(config.Cors.AllowedOrigins);

// ── Persistence ──
// Registered by the host, which owns the connection string and the provider. Migrations are applied before
// the service reports ready, so it never serves traffic against a schema it was not built for.
// Discovered by EF from the application container rather than added to the options, because the Aspire
// registration takes an options callback with no service provider in it. A singleton because one instance
// serves every context; what would otherwise be shared state is keyed by context inside it.
builder.AddNpgsqlDbContext<OrchestratorDbContext>(
    connectionName: "orchestrator-db",
    configureSettings: settings =>
        settings.ConnectionString = PostgresConnectionStrings.WithoutGssEncryption(settings.ConnectionString),
    configureDbContextOptions: options => options.UseNpgsql(
        npgsqlOptions => npgsqlOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)
    )
);
// Seeded, not just migrated: the platform principal has to exist before any background work can write,
// because CreatedById is a foreign key and system writes have to point at something. What is seeded is
// Infrastructure's business; the host supplies only the administrator's address, which it shares with Identity.
builder.Services.AddOrchestratorSeeding(new PlatformSeedConfig(config.Identity?.DefaultAdmin.Email));

// ── Subscriptions ──
// The connection the schema publishes running provisioning transcripts over. This service keeps no state in
// Redis — the multiplexer is here only so subscribers reach a topic whichever replica published it, which
// the in-memory provider cannot do. See ProvisioningSubscriptions.
builder.AddRedisClient("cache");

// ── Durable execution ──
// A client, and deliberately no worker (ADR007). Starting a workflow is not executing one: a client needs no
// workflow definitions and runs no activity code, so this service gains the ability to say "deploy that"
// without gaining the ability to do it — which is the authority that keeping Workers out of the services was
// removing in the first place. The definitions live in the platform Worker, and it changes this service's
// state the way any other caller does, over the public API with a bounded service account.
//
// AddWorkflowTriggers registers that client, along with the table this service writes owed workflow starts
// into and the dispatcher that drains it (ADR007). The dispatcher is in this process because the table is
// this service's own — a separate deployable would need credentials to a database it does not own, which is
// the privilege keeping Workers out of the services removes. It is a plain hosted service with no dependency
// on the request pipeline, so a deployment that wants dispatch isolated runs this same image with
// WorkflowTriggers:Enabled off here and on in a replica set of its own.
builder.AddWorkflowTriggers<OrchestratorDbContext>();

builder.Services.AddOrchestratorApplication();
builder.Services.AddOrchestratorInfrastructure();

// ── Transcripts ──
// Where step transcripts are kept and for how long (ADR013): files on a volume unless the deployment names a
// bucket or a container, encrypted under the key ring below in every case. Never the temporary directory outside
// development, where a restart would take every transcript with it.
if (config.Transcripts.UsesDisk
    && string.Equals(config.Transcripts.Directory, TranscriptsConfig.DefaultDirectory, StringComparison.Ordinal)
    && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException(
        $"{TranscriptsConfig.SectionName}:{nameof(TranscriptsConfig.Directory)} is the temporary directory. "
        + "Outside Development transcripts kept there are lost with the container. Give a mounted volume, or keep "
        + $"them in a bucket or a container with {TranscriptsConfig.SectionName}:{nameof(TranscriptsConfig.Store)}="
        + $"{TranscriptsConfig.S3Store} or {TranscriptsConfig.AzureBlobStore}.");
}

builder.Services.AddTranscripts(config.Transcripts);

// ── Installation credentials ──
// What the installation declares, reconciled on every start, with the secrets held in memory and given only to the
// broker (ADR018).
builder.Services.AddInstallationCredentials(config.Credentials);

// ── Audit retention ──
// How long the trail keeps an entry, and how many it keeps whatever their age (ADR003). The Worker's schedule asks;
// this service decides what is due.
builder.Services.AddAuditRetention(config.Audit);

// ── Drift checks ──
// How old a placement's latest drift check may be (ADR005). The Worker's schedule asks; this service decides what is due.
builder.Services.AddDriftChecks(config.Drift);

// ── Documentation ──
// How much of a team's documentation folder a read takes (ADR021).
builder.Services.AddDocumentationLimits(config.Documentation);

// ── Webhooks ──
// Where every webhook event says it comes from, and where its links lead: the Portal's public origin (ADR020).
builder.Services.AddWebhookSource(config.Webhooks);

// ── Data Protection ──
//
// The key ring that encrypts every connected execution target's credential. In this service's own
// database, beside the ciphertext it unlocks, for the reason Identity's is: keys are few, long-lived,
// and a ring that dies with the pod makes every stored credential unreadable on restart.
//
// The application name is pinned because it salts key derivation — changing it makes every existing
// credential unreadable. Encrypted at rest when a certificate is supplied, and required outside
// development: these rows are the keys to an organization's cloud accounts, and unencrypted they turn
// read access on one table into the ability to use every one of them. The framework announces the gap
// at startup — "No XML encryptor configured" — and proceeds anyway, which is why this is checked here.
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("Lembos.Orchestrator")
    .PersistKeysToDbContext<OrchestratorDbContext>();

if (config.DataProtection.HasKeyProtectionCertificate)
{
    var keyProtection = config.DataProtection.GetKeyProtectionCertificate();

    // UnprotectKeysWithAnyCertificate names the same certificate so turning this on is not a flag day:
    // keys written before it stay readable, keys written after are encrypted.
    dataProtection
        .ProtectKeysWithCertificate(keyProtection)
        .UnprotectKeysWithAnyCertificate(keyProtection);
}
else if (!builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException(
        $"{DataProtectionConfig.SectionName}:{nameof(DataProtectionConfig.KeyProtectionCertificateBase64)} "
        + "is required outside Development. Without it the execution-target credentials in this "
        + "service's database are stored under an unencrypted key ring. A PEM pair in "
        + $"{nameof(DataProtectionConfig.KeyProtectionCertificatePem)} and "
        + $"{nameof(DataProtectionConfig.KeyProtectionPrivateKeyPem)} serves as well.");
}

// The single abstraction neither layer can register: it is read from the validated token.
builder.Services.AddHttpContextAccessor();

// One implementation, unconditionally. Every caller arrives the same way — a bearer token, resolved here —
// including the platform Worker, whose directory sync presents a service account bounded by the Provisioner
// role. There is no code path in this service that can obtain authority a request could not.
// The caller, or the platform itself in a scope an in-process trigger handler opened (ActingAsPlatform).
builder.Services.AddScoped<ICurrentPrincipal>(services =>
    services.GetRequiredService<ActingAsPlatform>().IsOn
        ? PlatformActor.Instance
        : new HttpCurrentPrincipal(services.GetRequiredService<IHttpContextAccessor>()));

// ── API surface ──
// Authentication is conditional; authorization is not. Every field in the schema carries a permission
// policy, so a missing policy provider makes the schema fail to build rather than fail open.
builder.Services.AddResourceServerAuthentication(config.Identity);

// Who each schema is served to: the platform's own machines the internal one, everybody else the public one (ADR006).
builder.Services.AddInternalListenerPolicies();

// The schema. Everything in it is discovered from Lembos.Orchestrator.GraphQL — this host contributes only
// the one exception it owns that the schema layer cannot name for itself.
builder.AddOrchestratorGraphQL(exception => exception switch
{
    // Someone else changed the aggregate first. Kept distinct from a domain rejection because retrying *is*
    // the correct response here, once the caller has re-read — and a code that looked like a rejection would
    // send a caller into a retry loop that never ends.
    DbUpdateConcurrencyException => new ErrorMapping(
        "PRECONDITION_FAILED", "The entity was modified by someone else."),

    _ => null
});

// The Orchestrator's own exception types are mapped by the schema's error filter now, not here: a GraphQL
// response carries errors in its body rather than in a status code, and having the table in two places is
// two places for it to disagree. This registration remains so that anything outside the GraphQL endpoint —
// a bad path, a failure in the health endpoints — still answers with a document rather than a stack trace.
builder.Services.AddLembosProblemDetails(_ => null);

// What an address may fail to authenticate before it is refused unread. A singleton, because the window is the
// state: see UnauthenticatedRateLimiting, and RateLimitConfig for each principal's own.
builder.Services.AddSingleton<UnauthenticatedRateLimiting>();

var app = builder.Build();

// Forwarded headers are already applied by this point, by the startup filter AddHeadersForwarding installs.
app.UseApiSecurityHeaders();
app.UseLembosExceptionHandling();
app.UseInternalListener(config.Internal.Port);
app.UseCors();

// Ahead of authentication, so an address that has spent its window on tokens Identity would not vouch for is
// turned away before its next one is sent there to introspect. Behind CORS, so a browser can read the refusal.
app.UseMiddleware<UnauthenticatedRateLimiting>();

app.UseAuthentication();
app.UseAuthorization();

app.MapDefaultEndpoints();

// Subscriptions travel over the internal endpoint, so the upgrade has to be possible before it is mapped.
// Without this a subscription is accepted, negotiates, and then fails at the upgrade with a 400 that says
// nothing about which middleware was missing.
app.UseWebSockets();

// One endpoint per schema (ADR009): the public contract, and on the internal listener everything the platform's own
// machines are served. The policy here is the outer gate — who may be served this schema at all (ADR006) — and
// without a principal there is nothing for the field-level policies to evaluate, so an unauthenticated caller is
// refused before the query is even parsed.
//
// The bundled IDE, in development only. MapGraphQL serves it by default, and while it is behind the same
// authorization as the endpoint itself, a schema explorer is a development affordance rather than something a
// deployed API has any reason to offer.
app.MapGraphQL(PublicSurface.PublicPath)
    .RequireAuthorization(InternalListener.PublicCallers)
    .WithOptions(options => options.Tool.Enable = builder.Environment.IsDevelopment());

app.MapGraphQL(PublicSurface.InternalPath, PublicSurface.InternalSchema)
    .RequireAuthorization(InternalListener.InternalCallers)
    .WithOptions(options => options.Tool.Enable = builder.Environment.IsDevelopment());

// Terraform's http backend for the state the platform keeps, on the internal listener beside the internal schema: the
// access a group was handed is the whole of its authority, so it takes no token of Identity's (ADR012).
app.MapStateEndpoint();

// Runs the host normally, and additionally serves `schema export`. That command is how
// orchestrator.schema.graphql is produced — the artifact every consumer generates a client from — so it has
// to come from the same composition that serves traffic rather than from a second description of it.
return await app.RunWithGraphQLCommandsAsync(args);
