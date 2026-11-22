using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.SourceInterfaces;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Which workflows a subject's page lists, and who may read them (ADR012). Work at instances is about an environment, a
/// resource or a component. A check is about a target, a credential or a blueprint version, and a reading is about a
/// version's source. A blueprint's page lists the checks of all its versions and the readings of their sources. A
/// build's page lists the releases that carry it, which are its component's work.
/// </summary>
/// <remarks>
/// <b>A check is read under its subject's read permission</b>, as the subject itself is, as well as under the
/// permission to read work. What a check found — who a credential signs in as, which hosts answered — is the subject's
/// information, so only those who may read the subject see it.
/// </remarks>
public sealed class ActivitySubjectResolver(
    IBlueprintReader blueprints,
    ISourceInterfaceReader readings,
    IArtifactReader artifacts,
    ICurrentPrincipal principal)
{
    /// <summary>Every type of work a subject's Activity lists.</summary>
    public static readonly IReadOnlyList<WorkflowType> Listed =
    [
        WorkflowType.Provision, WorkflowType.DraftVersionPreview, WorkflowType.Release, WorkflowType.Teardown,
        WorkflowType.Drain, WorkflowType.DriftCheck, WorkflowType.CheckConnection, WorkflowType.InspectModule,
        WorkflowType.InspectChart
    ];

    /// <summary>
    /// The work that <paramref name="subjectId"/>'s Activity lists, of <paramref name="types"/> and with
    /// <paramref name="statuses"/>. For a build, this is the releases that carry it. For any other subject, it is the
    /// subject's own work (<see cref="SubjectsOfAsync"/>).
    /// </summary>
    public async ValueTask<WorkflowFilter> FilterOfAsync(
        Guid subjectId,
        IReadOnlyList<WorkflowType> types,
        IReadOnlyList<AttemptStatus> statuses,
        CancellationToken ct)
    {
        if (Holds(PermissionNames.InfrastructureArtifactsRead) && await artifacts.GetAsync(subjectId, ct) is not null)
            return new WorkflowFilter([], types, statuses, EntityRef.To(InfrastructureEntityTypes.Artifact, subjectId));

        return new WorkflowFilter(await SubjectsOfAsync(subjectId, ct), types, statuses);
    }

    /// <summary>
    /// The subjects whose work <paramref name="subjectId"/>'s Activity lists. Ids are unique across types, so the id is
    /// looked up as every type of subject at once. A subject whose read permission the reader lacks adds nothing.
    /// </summary>
    public async ValueTask<IReadOnlyList<EntityRef>> SubjectsOfAsync(Guid subjectId, CancellationToken ct)
    {
        List<EntityRef> subjects =
        [
            EntityRef.To(DeliveryEntityTypes.Environment, subjectId),
            EntityRef.To(CatalogEntityTypes.Resource, subjectId),
            EntityRef.To(CatalogEntityTypes.Component, subjectId)
        ];

        if (Holds(PermissionNames.InfrastructureExecutionTargetsRead))
            subjects.Add(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, subjectId));

        if (Holds(PermissionNames.InfrastructureCredentialsRead))
            subjects.Add(EntityRef.To(InfrastructureEntityTypes.Credential, subjectId));

        if (Holds(PermissionNames.InfrastructureBlueprintsRead) && await blueprints.GetAsync(subjectId, ct) is { } blueprint)
        {
            var versionIds = blueprint.Versions.Select(version => version.Id).ToList();
            subjects.AddRange(versionIds.Select(id => EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, id)));
            subjects.AddRange((await readings.ListIdsOfVersionsAsync(versionIds, ct))
                .Select(id => EntityRef.To(InfrastructureEntityTypes.SourceInterface, id)));
        }

        return subjects;
    }

    /// <summary>
    /// Whether the reader may read <paramref name="workflow"/> itself. Work at instances needs only the permission to
    /// read work. A check or a reading also needs its subject's read permission.
    /// </summary>
    public bool MayRead(Workflow workflow) => workflow switch
    {
        InstanceWorkflow => true,
        CheckConnectionWorkflow { Subject.Type: InfrastructureEntityTypes.ExecutionTarget } =>
            Holds(PermissionNames.InfrastructureExecutionTargetsRead),
        CheckConnectionWorkflow { Subject.Type: InfrastructureEntityTypes.Credential } =>
            Holds(PermissionNames.InfrastructureCredentialsRead),
        CheckConnectionWorkflow or InspectWorkflow => Holds(PermissionNames.InfrastructureBlueprintsRead),
        _ => false
    };

    private bool Holds(string permission) => principal.HasPermission(Permission.Parse(permission));
}
