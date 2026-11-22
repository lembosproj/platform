using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Hosting;

namespace Lembos.Platform.Worker.Hosting.Workers;

/// <summary>
/// Mirrors the external directory into the platform's principals.
/// </summary>
/// <remarks>
/// Runs as the Directory Synchronizer, whose Provisioner role is what lets it register and archive people —
/// and is the only role it holds, so a bug here cannot deploy anything or change a workload instance.
/// </remarks>
internal sealed class DirectorySyncWorker(WorkerConfiguration config) : IQueueWorker
{
    public string TaskQueue => PlatformWorkflows.DirectorySyncQueue;

    public BuiltInServiceAccount ServiceAccount => BuiltInServiceAccounts.DirectorySynchronizer;

    public void Register(QueueWorkerContext context) => context.AddDirectorySync(config.Directories);
}
