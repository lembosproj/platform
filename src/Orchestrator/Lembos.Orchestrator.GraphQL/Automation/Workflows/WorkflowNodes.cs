using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows;

// A workflow per type: an interface with what every workflow has, and a type each (ADR012). Each implementation is
// registered here: an interface knows nothing of the types a reader may meet unless the schema is told.

[InterfaceType<WorkflowDto>]
public static partial class WorkflowNode;

[ObjectType<CheckConnectionWorkflowDto>]
public static partial class CheckConnectionWorkflowNode;

[ObjectType<InspectModuleWorkflowDto>]
public static partial class InspectModuleWorkflowNode;

[ObjectType<InspectChartWorkflowDto>]
public static partial class InspectChartWorkflowNode;

[ObjectType<ProvisionWorkflowDto>]
public static partial class ProvisionWorkflowNode;

[ObjectType<DraftVersionPreviewWorkflowDto>]
public static partial class DraftVersionPreviewWorkflowNode;

[ObjectType<WorkflowSummaryDto>]
public static partial class WorkflowSummaryNode;

[ObjectType<ReleaseWorkflowDto>]
public static partial class ReleaseWorkflowNode;

[ObjectType<TeardownWorkflowDto>]
public static partial class TeardownWorkflowNode;

[ObjectType<DriftCheckWorkflowDto>]
public static partial class DriftCheckWorkflowNode;

[ObjectType<DrainWorkflowDto>]
public static partial class DrainWorkflowNode;

// A step group per kind: an interface with what every group has, one between for the groups that work on an instance,
// and a type each, so a reader is never offered a gate's build as null.

[InterfaceType<StepGroupDto>]
public static partial class StepGroupNode;

[ObjectType<GateStepGroupDto>]
public static partial class GateStepGroupNode;

[ObjectType<CheckStepGroupDto>]
public static partial class CheckStepGroupNode;

[ObjectType<InspectStepGroupDto>]
public static partial class InspectStepGroupNode;

[InterfaceType<InstanceStepGroupDto>]
public static partial class InstanceStepGroupNode;

[ObjectType<ProvisionStepGroupDto>]
public static partial class ProvisionStepGroupNode;

[ObjectType<PreviewStepGroupDto>]
public static partial class PreviewStepGroupNode;

[ObjectType<ReleaseStepGroupDto>]
public static partial class ReleaseStepGroupNode;

[ObjectType<TeardownStepGroupDto>]
public static partial class TeardownStepGroupNode;

[ObjectType<DriftCheckStepGroupDto>]
public static partial class DriftCheckStepGroupNode;

[ObjectType<DrainStepGroupDto>]
public static partial class DrainStepGroupNode;

[ObjectType<DestinationStepGroupDto>]
public static partial class DestinationStepGroupNode;

// What a finished step found: an interface, and one type per step type with only what that step reports, so a reader
// is never offered a digest of a probe as null.

[InterfaceType<StepReportDto>]
public static partial class StepReportNode;

[ObjectType<ProbeTargetReportDto>]
public static partial class ProbeTargetReportNode;

[ObjectType<VerifyIdentityReportDto>]
public static partial class VerifyIdentityReportNode;

[ObjectType<ProbeSourceAccessReportDto>]
public static partial class ProbeSourceAccessReportNode;

[ObjectType<ReadDirectoryReportDto>]
public static partial class ReadDirectoryReportNode;

[ObjectType<FetchArtifactReportDto>]
public static partial class FetchArtifactReportNode;

[ObjectType<ReadInterfaceReportDto>]
public static partial class ReadInterfaceReportNode;

[ObjectType<RecordInterfaceReportDto>]
public static partial class RecordInterfaceReportNode;

[ObjectType<ImportInterfaceReportDto>]
public static partial class ImportInterfaceReportNode;

[ObjectType<ResolveConfigurationReportDto>]
public static partial class ResolveConfigurationReportNode
{
    /// <summary>The target the group's tool runs against. Null where it runs against none.</summary>
    [FieldPermission(PermissionNames.InfrastructureExecutionTargetsRead)]
    public static async Task<ExecutionTargetModel?> GetExecutionTargetAsync(
        [Parent] ResolveConfigurationReportDto report,
        IExecutionTargetByIdDataLoader executionTargetById,
        CancellationToken cancellationToken) =>
        report.ExecutionTargetId is { } id ? await executionTargetById.LoadAsync(id, cancellationToken) : null;
}

[ObjectType<InitReportDto>]
public static partial class InitReportNode;

[ObjectType<PlanReportDto>]
public static partial class PlanReportNode;

[ObjectType<EvaluatePolicyReportDto>]
public static partial class EvaluatePolicyReportNode;

[ObjectType<RenderReportDto>]
public static partial class RenderReportNode;

[ObjectType<DiffReportDto>]
public static partial class DiffReportNode;

[ObjectType<ApplyReportDto>]
public static partial class ApplyReportNode;

[ObjectType<UpgradeReportDto>]
public static partial class UpgradeReportNode;

[ObjectType<DriftReportDto>]
public static partial class DriftReportNode;

[ObjectType<AwaitGraceReportDto>]
public static partial class AwaitGraceReportNode;

[ObjectType<DestroyReportDto>]
public static partial class DestroyReportNode;

[ObjectType<UninstallReportDto>]
public static partial class UninstallReportNode;

[ObjectType<DecommissionReportDto>]
public static partial class DecommissionReportNode;

[ObjectType<AwaitEmptyReportDto>]
public static partial class AwaitEmptyReportNode;

[ObjectType<AwaitQueueReportDto>]
public static partial class AwaitQueueReportNode;

[ObjectType<AwaitDestinationReportDto>]
public static partial class AwaitDestinationReportNode;

[ObjectType<ExitDestinationReportDto>]
public static partial class ExitDestinationReportNode;

[ObjectType<ReadOutputsReportDto>]
public static partial class ReadOutputsReportNode;

[ObjectType<ReadStatusReportDto>]
public static partial class ReadStatusReportNode;
