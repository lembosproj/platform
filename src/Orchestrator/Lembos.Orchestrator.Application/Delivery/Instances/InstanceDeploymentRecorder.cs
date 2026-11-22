using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// The instance that an instance step group works on: what is deployed there before the group runs, and where what it
/// built is recorded (ADR005). The instance is the record of what is deployed.
/// </summary>
internal static class InstanceDeploymentRecorder
{
    /// <summary>
    /// The instance of a subject at a level: a workload's in its slot, the environment's foundation, or a slot. Null
    /// where it has not been realised.
    /// </summary>
    public static async ValueTask<Instance?> OfAsync(
        InstanceType instanceType,
        EntityRef subjectRef,
        Guid environmentId,
        string slotName,
        IWorkloadInstanceReader workloads,
        IEnvironmentInstanceReader environments,
        CancellationToken ct) =>
        instanceType switch
        {
            InstanceType.Component or InstanceType.Resource =>
                await workloads.GetByKeyAsync(subjectRef, environmentId, slotName, ct),
            InstanceType.Foundation => await environments.GetFoundationAsync(environmentId, ct),
            _ => await environments.GetAsync(subjectRef.Id, ct)
        };

    /// <summary>
    /// Records what an instance step group left deployed at its instance: the deployment and, for a workload, that
    /// what is there now is what it was asked to build. Nothing is recorded where the instance is gone.
    /// </summary>
    internal static async ValueTask RecordDeploymentAsync(
        InstanceFacts work,
        Deployment deployment,
        IWorkloadInstanceRepository workloads,
        IEnvironmentInstanceRepository environments,
        Guid? actorId,
        CancellationToken ct)
    {
        if (await OfAsync(work.InstanceType, work.SubjectRef, work.EnvironmentRef.Id, work.SlotName, workloads, environments, ct)
            is not { } instance)
        {
            return;
        }

        instance.RecordDeployment(deployment, rollsBack: work.IsRollback, actorId);

        switch (instance)
        {
            case WorkloadInstance workload:
                // What the group was told to build is now what is there. Whether it stays healthy is a reconciler's
                // question; this is the one report the build itself can make.
                workload.RecordObservedState(
                    new ObservedState(
                        deployment.BlueprintVersionRef, deployment.ArtifactRef, workload.Desired.InputsJson,
                        HealthStatus.Healthy, "workflow"),
                    deployment.DeployedAt);
                workloads.Update(workload);
                break;
            case SlotInstance slot:
                environments.Update(slot);
                break;
            case FoundationInstance foundation:
                environments.Update(foundation);
                break;
        }
    }
}
