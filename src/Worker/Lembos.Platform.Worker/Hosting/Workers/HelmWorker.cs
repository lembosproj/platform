using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tools.Execution.Capacity;
using Lembos.Platform.Worker.Tools.Helm.Hosting;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups.Hosting;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Hosting.Workers;

/// <summary>
/// The fleet that runs Helm: a component rolled out as a chart, or a resource installed as one. Its tool work, and an
/// instance step group's, lands here when its blueprint names Helm (ADR012).
/// </summary>
/// <remarks>
/// The group itself is served on the tool-neutral queue (<see cref="ExecutionWorker"/>). This fleet's connection
/// checks use a queue of their own, so they never wait for a tool step (<see cref="CheckWorker"/>, ADR018).
/// </remarks>
internal sealed class HelmWorker : IQueueWorker
{
    public string TaskQueue => PlatformWorkflows.HelmExecutionQueue;

    public BuiltInServiceAccount ServiceAccount => BuiltInServiceAccounts.ExecutionAgent;

    public void Register(QueueWorkerContext context)
    {
        // Admission is the worker's, shared with the terraform queue: a chart is a tarball and nothing shared needs
        // protecting, but a rollout is still a process on this pod's CPU and memory (ADR012).
        context.Worker.ConfigureOptions()
            .Configure<ToolSlotSupplier>((options, steps) => options.Tuner = ToolWorkerTuner.For(steps));

        context.AddHelm();
        context.AddHelmInstanceSteps();
    }
}
