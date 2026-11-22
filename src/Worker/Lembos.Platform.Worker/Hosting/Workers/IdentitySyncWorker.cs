using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Workflows.IdentitySync.Hosting;

namespace Lembos.Platform.Worker.Hosting.Workers;

/// <summary>
/// Keeps sign-in accounts in agreement with the platform's record of its people.
/// </summary>
/// <remarks>
/// Runs as the Directory Synchronizer, whose Provisioner role is what lets it register, archive and re-scope
/// people — and is the only role it holds, so a bug here cannot deploy anything or change a workload instance.
/// </remarks>
internal sealed class IdentitySyncWorker : IQueueWorker
{
    // From the shared catalogue rather than declared here. Both ends of a queue have to agree and the other
    // end is in another process — two of them, in fact, since the Orchestrator and Identity both write
    // triggers naming it.
    public string TaskQueue => PlatformWorkflows.IdentitySyncQueue;

    public BuiltInServiceAccount ServiceAccount => BuiltInServiceAccounts.DirectorySynchronizer;

    public void Register(QueueWorkerContext context) => context.AddIdentitySync();
}
