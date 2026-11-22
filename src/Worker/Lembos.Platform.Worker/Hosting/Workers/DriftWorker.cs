using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Workflows.Drift.Hosting;

namespace Lembos.Platform.Worker.Hosting.Workers;

/// <summary>
/// Notices drift: asks which live placements are due a drift check, and starts one at each (ADR005).
/// </summary>
/// <remarks>
/// Runs as the Drift Reconciler. Its role sees what is running and reports what it observed, and it holds nothing
/// that changes what is asked for, so the sweep cannot fix drift by moving the target. Each check it starts runs on
/// its tool's queue as the Execution Agent, like a check that a person asks for.
/// </remarks>
internal sealed class DriftWorker(WorkerConfiguration config) : IQueueWorker
{
    public string TaskQueue => PlatformWorkflows.DriftQueue;

    public BuiltInServiceAccount ServiceAccount => BuiltInServiceAccounts.DriftReconciler;

    public void Register(QueueWorkerContext context) => context.AddDriftSweep(config.Drift);
}
