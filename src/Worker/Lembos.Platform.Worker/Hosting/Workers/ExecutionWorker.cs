using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Workflows.Checks.Hosting;
using Lembos.Platform.Worker.Workflows.Documentation.Hosting;
using Lembos.Platform.Worker.Workflows.Hosting;
using Lembos.Platform.Worker.Workflows.Inspection.Hosting;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups.Hosting;
using Lembos.Platform.Worker.Workflows.Liveness.Hosting;
using Lembos.Platform.Worker.Workflows.Retention.Hosting;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Hosting.Workers;

/// <summary>
/// The platform's bookkeeping on the tool-neutral queue: the check, inspect and instance step group workflows, the
/// parts of their steps that need no binary, and the sweeps.
/// </summary>
/// <remarks>
/// <b>Split from the tools on purpose</b> (ADR012). Preparing a group, resolving its configuration and recording how
/// each step ended are calls to the Orchestrator that any worker can serve. Only the tool work needs Terraform or
/// Helm, and it is sent to the queue of a fleet that has the binary. So the trigger starts a group without knowing
/// which tool its blueprint uses, and a fleet carries only the binaries it runs.
/// <para>
/// The sweeps run here because this queue's account, the Execution Agent, holds the permissions they use: settling a
/// group that nothing reports on, and removing what retention has made due. No person holds these permissions.
/// </para>
/// </remarks>
internal sealed class ExecutionWorker : IQueueWorker
{
    public string TaskQueue => PlatformWorkflows.ExecutionQueue;

    public BuiltInServiceAccount ServiceAccount => BuiltInServiceAccounts.ExecutionAgent;

    public void Register(QueueWorkerContext context)
    {
        // Generous: everything here is a one-second read or write, and a transition must never queue behind something
        // slow.
        context.Worker.ConfigureOptions(options => options.MaxConcurrentActivities = 32);

        context.AddCheckConnectionWorkflow();
        context.AddInspectWorkflow();
        context.AddReadDocumentationWorkflow();
        context.AddInstanceStepGroupWorkflows();
        context.AddWorkflowStepEndings();
        context.AddGroupLiveness();
        context.AddTranscriptRetention();
        context.AddAuditRetention();
        context.AddDriftCheckRetention();
    }
}
