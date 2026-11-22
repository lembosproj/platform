using System.Net.Http.Headers;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Hosting;

/// <summary>Mirrors the external directory into the platform's principals, on a schedule of its own.</summary>
internal static class DirectorySyncRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddDirectorySync(DirectorySources directories)
        {
            // The Orchestrator client is registered once by the host, because it is one type with one
            // pipeline and several workers call it as different accounts. What makes these calls carry
            // the Provisioner role is the interceptor the host puts on the worker composing this.

            // The Identity Server's management surface, on its own non-published port. Same account as the
            // sync's other calls — the separate listener is defence in depth, not a second trust model.
            context.Authenticate(
                context.ServiceCollection.AddHttpClient(
                    DirectorySyncActivities.IdentityClientName,
                    client => client.BaseAddress = new Uri(context.Services.IdentityInternal)));

            // ── Directory ──
            // Registered only when configured. A developer without a directory's credentials gets a running worker
            // with no source rather than a host that refuses to start, which keeps them optional for everyone not
            // working on onboarding.
            // One at most: the sync reconciles one roster, matched by one provider's ids. The contract never sends
            // two, so two here is a hand-edited deployment that would otherwise read whichever registered last.
            if (directories.Enabled.Count > 1)
            {
                throw new InvalidOperationException(
                    $"More than one directory is turned on ({string.Join(", ", directories.Enabled)}). A platform reads "
                    + "one, named by platform:directory:provider (ADR010).");
            }

            var userAgent = new ProductInfoHeaderValue("Lembos-Platform-Worker", null);

            // Every source reads with a token the broker issues per read; none holds a secret of its own (ADR018).
            context.ServiceCollection.AddTransient<IDirectoryCredentials, DirectoryCredentials>();

            if (directories.GitHub.Enabled)
            {
                context.ServiceCollection.AddHttpClient<IDirectorySource, GitHubDirectorySource>(client =>
                {
                    client.BaseAddress = new Uri("https://api.github.com/");
                    // Required by GitHub, which rejects requests without one.
                    client.DefaultRequestHeaders.UserAgent.Add(userAgent);
                    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
                });
            }

            if (directories.GitLab.Enabled)
            {
                context.ServiceCollection.AddHttpClient<IDirectorySource, GitLabDirectorySource>(client =>
                {
                    // The instance's own path kept, for one served under a prefix rather than at its host's root.
                    client.BaseAddress = new Uri($"{directories.GitLab.Url.AbsoluteUri.TrimEnd('/')}/api/v4/");
                    client.DefaultRequestHeaders.UserAgent.Add(userAgent);
                });
            }

            if (directories.Entra.Enabled)
            {
                context.ServiceCollection.AddHttpClient<IDirectorySource, EntraDirectorySource>(client =>
                {
                    client.BaseAddress = new Uri("https://graph.microsoft.com/v1.0/");
                    client.DefaultRequestHeaders.UserAgent.Add(userAgent);
                });
            }

            if (directories.Okta.Enabled)
            {
                context.ServiceCollection.AddHttpClient<IDirectorySource, OktaDirectorySource>(client =>
                    client.DefaultRequestHeaders.UserAgent.Add(userAgent));
            }

            context.Worker
                .AddWorkflow<DirectorySyncWorkflow>()
                .AddWorkflow<DirectoryArrivalWorkflow>()
                .AddScopedActivities<DirectorySyncActivities>()
                .AddScopedActivities<DirectoryArrivalActivities>();

            // The recurring sync, registered with Temporal rather than run from a timer here — a timer stops with
            // the process, doubles up across replicas, and leaves no record of whether a run happened. Its
            // cadence and its deprovisioning thresholds come from the platform contract: the interval is the
            // window in which a departure has not yet taken effect, and the thresholds decide when the platform
            // stops believing what the directory told it. Neither is the sync's own business to decide.
            //
            // Handed the queue the worker polls rather than reading it back out of configuration, so the schedule it
            // creates and the worker registered above cannot name different ones.
            var taskQueue = context.Worker.TaskQueue;
            context.ServiceCollection.AddSingleton<IHostedService>(services =>
                ActivatorUtilities.CreateInstance<DirectorySyncScheduler>(services, taskQueue, directories.Enabled.Count > 0));
        }
    }
}
