using Lembos.Core.Execution;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Hosting.Workers;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using Lembos.ServiceDefaults;
using Lembos.ServiceDefaults.Temporal;

// ── Helm's post-renderer ──
// Started by helm to stamp an instance's marks on what a chart renders (ADR012): it reads the manifest, writes it back
// and leaves, before anything a service needs is built — no configuration, no connection, nothing logged to standard
// output, which helm installs as the manifest.
if (args is [HelmPostRenderer.Command, .. var marks])
    Environment.Exit(HelmPostRenderer.Run(marks, Console.In, Console.Out, Console.Error));

var builder = WebApplication.CreateBuilder(args);

// ── Platform defaults ──
// Temporal's activity sources are named here for the same reason every other host names them: a source
// nobody subscribes to records nothing, and a sync is precisely the thing whose absence is hardest to
// notice (ADR009).
builder.AddServiceDefaults(TemporalExtensions.ActivitySources);

// ── Configuration ──
// Everything this worker reads, bound and checked in one pass before anything is composed against it. Each
// section is registered as it is bound, so nothing below reaches for IConfiguration again — which is what
// keeps a value from being read twice with two different fallbacks.
//
// One pass rather than one per section, because these are typically misconfigured together: a deployment
// that forgot to supply one block usually forgot its neighbour, and finding that out one restart at a time
// costs a morning.
var config = builder.AddWorkerConfiguration();

// ── Workers ──
// One per task queue this host serves (Hosting/Workers). Each brings its queue and its service account, and composes
// the registrations of what runs on that queue — each workflow's and each tool's own, in its folder — so adding a
// queue is an entry in this list rather than another branch through composition. That is what ADR007 needs of this
// process: the execution workflow definitions live here alongside the directory sync, because a definition is only
// reachable by a Worker polling a queue and no Worker runs inside a service.
//
// The two syncs are mutually exclusive at run time rather than at composition: the directory sync creates its
// schedule only when a directory owns the platform's users, and the identity sync is started only when the platform
// owns them. Both are registered either way, so switching mode is a setting rather than a redeployment.
//
// Instance step groups are the first work against somebody else's infrastructure: one worker for the tool-neutral
// bookkeeping, one per tool. Registering every tool is what closes a hazard — a queue with nothing polling it is work
// that can be requested and never claimed, which is what a Helm rollout was until Helm had a worker.
builder.AddQueueWorkers(
    [
        // Only the directory sync and the notifications take configuration of their own: a directory's credentials
        // and deprovisioning thresholds, who mail comes from. What every worker needs — where the platform's services
        // are, and which account it authenticates as — arrives through the context the host hands it, paired with the
        // worker rather than shared across all of them.
        //
        // A tool reads its workspace settings where they are used, in the activities, rather than here: what they
        // bound is terraform, which the activities run.
        new DirectorySyncWorker(config),
        new IdentitySyncWorker(),
        new ExecutionWorker(),
        new ModuleWorker(),
        new HelmWorker(),

        // Each tool's connection checks, beside it rather than behind its tool steps: a fleet's check is answered
        // from the network and identity its tool steps use, and never waits for one to finish (ADR018).
        new CheckWorker(PlatformWorkflows.ModuleCheckQueue),
        new CheckWorker(PlatformWorkflows.HelmCheckQueue),

        // Notices drift, as the Drift Reconciler: starts a drift check at each live placement once its latest is older
        // than the platform's interval (ADR005).
        new DriftWorker(config),

        // Sends what the Orchestrator owes beyond the inbox — notifications and a group's webhooks — as the Notifier:
        // an account that can tell somebody something and do nothing else (ADR019, ADR020).
        new NotificationsWorker(config)
    ],
    config);

var app = builder.Build();

// Serves no API. The only routes are the health checks the app host probes — which is why this is a web
// host at all, since MapDefaultEndpoints is what maps them.
app.MapDefaultEndpoints();

app.Run();
