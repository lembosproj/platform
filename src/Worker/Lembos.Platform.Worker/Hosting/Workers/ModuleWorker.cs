using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tools.Execution.Capacity;
using Lembos.Platform.Worker.Tools.Terraform.Hosting;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups.Hosting;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Hosting.Workers;

/// <summary>
/// The fleet that runs modules with Terraform or OpenTofu, for what a provision or a deploy creates: an environment's
/// level, a resource, or a component a module deploys. Its tool work, and an instance step group's, lands here when
/// its blueprint names a module tool (ADR012). It fetches whichever binary the work names, and both binaries share its
/// provider cache.
/// </summary>
/// <remarks>
/// The group itself is served on the tool-neutral queue (<see cref="ExecutionWorker"/>). This fleet's connection
/// checks use a queue of their own, so they never wait for a tool step (<see cref="CheckWorker"/>, ADR018).
/// </remarks>
internal sealed class ModuleWorker : IQueueWorker
{
    public string TaskQueue => PlatformWorkflows.ModuleExecutionQueue;

    public BuiltInServiceAccount ServiceAccount => BuiltInServiceAccounts.ExecutionAgent;

    public void Register(QueueWorkerContext context)
    {
        // Admission is the worker's, shared with the helm queue: see ToolSlotSupplier (ADR012).
        context.Worker.ConfigureOptions()
            .Configure<ToolSlotSupplier>((options, steps) => options.Tuner = ToolWorkerTuner.For(steps));

        context.AddModuleTools();
        context.AddModuleInstanceSteps();
    }
}
