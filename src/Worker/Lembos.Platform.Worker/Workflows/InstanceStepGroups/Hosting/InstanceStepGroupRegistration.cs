using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups.Hosting;

/// <summary>
/// An instance step group's two halves and its cancel: the workflows that route them, and the tool work each fleet does
/// (ADR012).
/// </summary>
internal static class InstanceStepGroupRegistration
{
    extension(QueueWorkerContext context)
    {
        /// <summary>The halves and the cancel themselves, with the activities that route and stop them.</summary>
        /// <remarks>
        /// Composed by the execution worker, on the tool-neutral queue the Orchestrator starts them on, because
        /// deciding which fleet does the work needs no binary.
        /// </remarks>
        public void AddInstanceStepGroupWorkflows()
        {
            context.ServiceCollection.TryAddSingleton<IWorkflowCancellation, TemporalWorkflowCancellation>();

            context.Worker
                .AddWorkflow<InstanceStepGroupPlanWorkflow>()
                .AddWorkflow<InstanceStepGroupApplyWorkflow>()
                .AddWorkflow<InstanceStepGroupCancelWorkflow>()
                .AddScopedActivities<InstanceStepGroupRouting>()
                .AddScopedActivities<InstanceStepGroupCancelling>();
        }

        /// <summary>A module tool's work in both halves, composed by the module worker.</summary>
        public void AddModuleInstanceSteps()
        {
            RegisterHalves(context);
            context.Worker.AddScopedActivities<ModuleInstanceStepActivities>();
        }

        /// <summary>Helm's work in both halves, composed by Helm's worker.</summary>
        public void AddHelmInstanceSteps()
        {
            RegisterHalves(context);
            context.Worker.AddScopedActivities<HelmInstanceStepActivities>();
        }
    }

    /// <summary>What both tools' instance step group work shares: preparing it.</summary>
    private static void RegisterHalves(QueueWorkerContext context)
    {
        ToolServices.RegisterPreparation(context);
        context.ServiceCollection.TryAddScoped<InstanceStepGroupExecutor>();
    }
}
