using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Asks whether what is deployed at one component's or resource's instance is still what its tool left there, and
/// changes nothing (ADR005): a <see cref="DriftCheckStepGroup"/> at the instance.
/// </summary>
/// <remarks>
/// It is never a build and never the latest work at an instance. What it found is recorded on the instance, which reads
/// as drifted while the deployment it checked is in place.
/// </remarks>
public sealed class DriftCheckWorkflow : InstanceWorkflow
{
    // EF Core
    private DriftCheckWorkflow() { }

    private DriftCheckWorkflow(EntityRef subject, DriftCheckStepGroup group, Guid? createdById)
        : base(WorkflowType.DriftCheck, subject, [group], createdById)
    {
    }

    /// <summary>Never asked: a drift check has no policy step, since nothing it does is judged.</summary>
    public override PolicyEvaluationPhase GatePhase => PolicyEvaluationPhase.BeforeDeploy;

    public DriftCheckStepGroup Check => (DriftCheckStepGroup)InstanceStepGroups[0];

    /// <summary>
    /// Why what is deployed at <paramref name="instance"/> cannot be checked for drift; null where it can: a module's
    /// resources and a chart's objects alike.
    /// </summary>
    /// <param name="where">The instance as the reader names it: "here", or "at 'orders-db' in slot 'eu-west'".</param>
    public static string? RefusalAt(WorkloadInstance instance, string where = "here")
    {
        ArgumentNullException.ThrowIfNull(instance);

        return instance is { Lifecycle: not InstanceLifecycle.Live } or { Deployment: null }
            ? $"Nothing stands {where} to check for drift."
            : null;
    }

    /// <param name="subject">The component or the resource whose instance it checks: the page that lists it.</param>
    public static DriftCheckWorkflow For(EntityRef subject, DriftCheckStepGroup group, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(group);

        if (subject.Type is not (CatalogEntityTypes.Component or CatalogEntityTypes.Resource))
            throw new OrchestratorDomainException("A drift check is listed on a component's or a resource's page.");

        return new DriftCheckWorkflow(subject, group, createdById);
    }
}
