using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Organization;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// Everything a run or a Release needs to exist: principals, a system with a component
/// and a resource, an artifact, a published blueprint version, an execution target, and an environment
/// carrying one published version and one realised instance.
/// <para>
/// Assembled once because these three aggregates sit at the end of the chain — a deployment references a
/// component, an environment, a slot, and an artifact, and every one of those has its own required
/// relations. Rebuilt per test rather than shared, so no test can depend on another's leftovers.
/// </para>
/// <para>
/// The environment layer now takes two acts rather than one: a version <i>declares</i> the slots, and an
/// <see cref="EnvironmentInstance"/> is <i>realised</i> per declared slot and bound to a target. Both are
/// done here, because a scenario stopping after the publish would hand every test an environment that is
/// configured and cannot receive anything — which is exactly the state the four-phase model exists to make
/// visible, and not what these tests are about.
/// </para>
/// </summary>
internal sealed class DeliveryScenario
{
    internal required User Actor { get; init; }
    internal required Group Owner { get; init; }
    internal required SoftwareSystem System { get; init; }
    internal required Component Component { get; init; }
    internal required Resource Resource { get; init; }
    internal required Artifact Artifact { get; init; }
    internal required Blueprint Blueprint { get; init; }
    internal required BlueprintVersion BlueprintVersion { get; init; }
    internal required ExecutionTarget ExecutionTarget { get; init; }
    internal required DeliveryEnvironment Environment { get; init; }
    internal required EnvironmentVersion EnvironmentVersion { get; init; }
    internal required SlotInstance SlotInstance { get; init; }

    /// <summary>
    /// The component's placement in the one declared slot.
    /// </summary>
    /// <remarks>
    /// Seeded because requesting a deployment now reads it: which blueprint version a component should be
    /// running somewhere is the instance's desired state, so a scenario without one would hand every
    /// deployment test an environment where nothing can be deployed.
    /// </remarks>
    internal required WorkloadInstance Placement { get; init; }

    internal Guid ActorId => Actor.Id;
    internal Guid OwnerId => Owner.Id;

    /// <summary>The single declared slot. Named rather than keyed, which is what lets it survive a republish.</summary>
    internal SlotDefinition Slot => EnvironmentVersion.Slots.First();
    internal string SlotName => Slot.Name;

    /// <summary>
    /// Somebody other than the requester, an active member of the group <paramref name="groupId"/>, saved so that what
    /// they touch can name them.
    /// </summary>
    /// <remarks>
    /// A run is never approved by the person who asked for it. Who may agree is read from the groups a person is in and
    /// from the approve permission (ADR006), so an approver in no group, or without the permission, may agree to nothing.
    /// </remarks>
    /// <param name="approves">Whether they hold the approve permission. Without it they are a member who only reads.</param>
    internal static async Task<Guid> SeedApproverAsync(
        OrchestratorDbContext context, Guid groupId, string name = "Grace Hopper", bool approves = true)
    {
        var approver = new User(name, $"{name.Replace(' ', '.').ToLowerInvariant()}-{Guid.CreateVersion7():N}@example.test");
        approver.Activate(null);

        if (approves)
            approver.AssignRole(await ApprovingRoleAsync(context), null);

        (await context.Groups.SingleAsync(group => group.Id == groupId)).AddMember(approver, null);
        context.Users.Add(approver);
        await context.SaveChangesAsync();

        return approver.Id;
    }

    /// <summary>A role holding the approve permission, made once per database: role names are unique.</summary>
    private static async Task<Role> ApprovingRoleAsync(OrchestratorDbContext context) =>
        await context.Roles.SingleOrDefaultAsync(role => role.Name == ApprovingRole)
        ?? context.Roles.Add(TestData.Role(ApprovingRole, [Permission.AutomationWorkflowsApprove, Permission.AutomationWorkflowsRead])).Entity;

    private const string ApprovingRole = "approver";

    /// <summary>
    /// A group above the group that owns the scenario's work, so its members stand above the owning group.
    /// </summary>
    internal async Task<Guid> SeedGroupAboveAsync(OrchestratorDbContext context, string name = "organisation")
    {
        var above = new Group(name);
        context.Groups.Add(above);
        await context.SaveChangesAsync();

        (await context.Groups.SingleAsync(group => group.Id == OwnerId)).ChangeParent(above.Id, [above.Id], null);
        await context.SaveChangesAsync();

        return above.Id;
    }

    internal static async Task<DeliveryScenario> SeedAsync(
        OrchestratorDatabase database,
        EnvironmentStage? stage = null,
        string suffix = "",
        string? slotName = null,
        IReadOnlyList<SlotDimension>? dimensions = null)
    {
        var context = database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context, suffix);

        var system = TestData.SoftwareSystem(owner.Id, actor.Id, $"checkout{suffix}");
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();

        var component = TestData.Component(owner.Id, actor.Id, system.Id, $"checkout-api{suffix}");
        var resource = TestData.Resource(owner.Id, actor.Id, system.Id, $"checkout-db{suffix}");
        context.Components.Add(component);
        context.Resources.Add(resource);

        var artifact = TestData.Artifact(owner.Id, actor.Id, component.Id);
        context.Artifacts.Add(artifact);

        var executionTarget = TestData.ExecutionTarget(owner.Id, actor.Id, $"eu-west-1{suffix}");
        context.ExecutionTargets.Add(executionTarget);

        var blueprint = TestData.Blueprint(
            owner.Id, actor.Id, $"postgres{suffix}", BlueprintType.Resource, BlueprintToolType.Terraform);
        var blueprintVersion = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, "seeded", actor.Id);
        context.Blueprints.Add(blueprint);

        var environment = new DeliveryEnvironment(
            QualifiedName.Default($"prod{suffix}"), EnvironmentType.Dedicated,
            stage ?? EnvironmentStage.Production, owner.Id, null, actor.Id);

        // The environment attaches to the target seeded above rather than building a foundation of its
        // own: a scenario that provisioned a cluster would need a second blueprint run before any of
        // these tests could reach the thing they are about.
        var environmentVersion = environment.PublishNewVersion(
            "1.0.0",
            blueprintVersionRef: EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            targets: Hosting.On(executionTarget.ToRef()),
            requiredCapabilities: null,
            allowsCrossTargetSlots: false,
            // The undivided default unless a test needs a named slot — one it can later sit beside others.
            slots: slotName is null ? null : [new SlotDefinition(slotName, dimensions)],
            declaredOutputs: null,
            inputValues: null,
            description: "seeded",
            publishedByUserId: actor.Id);

        context.Environments.Add(environment);
        await context.SaveChangesAsync();

        // A blueprint version has to be confirmed fetchable before anything is allowed to run it, so the
        // probe result is recorded here rather than left Unknown — otherwise every resource-run test would be
        // asserting the availability guard instead of what it is about.
        blueprintVersion.RecordAvailability(
            BlueprintVersionAvailability.Available, null, "sha256:" + new string('a', 64), DateTimeOffset.UtcNow);

        // Realise the one declared slot, bind it to the target, and observe it — an instance left Pending
        // is not accepting work, so every placement in every test would be refused.
        var realisedSlot = environmentVersion.Slots.First().Name;
        var desired = EnvironmentDesiredState.For(environmentVersion, environmentVersion.Slots.First());

        var environmentInstance = new SlotInstance(
            environment.ToRef(), realisedSlot, desired, owner.Id, actor.Id);
        environmentInstance.BindTargets(Hosting.On(executionTarget.ToRef()), actor.Id);
        environmentInstance.RecordObservedState(
            new EnvironmentObservedState(
                desired.EnvironmentVersionRef, desired.Signature,
                desired.BlueprintVersionRef, null, HealthStatus.Healthy, "seeded"),
            DateTimeOffset.UtcNow,
            actor.Id);

        context.SlotInstances.Add(environmentInstance);
        await context.SaveChangesAsync();

        // What the component is meant to be running here. A deployment closes the gap between this and
        // what is observed, so it is what says which chart a rollout installs.
        var placement = WorkloadInstance.For(
            InstanceType.Component,
            EntityRef.To(CatalogEntityTypes.Component, component.Id),
            environment.ToRef(),
            environmentInstance.Id,
            realisedSlot,
            new DesiredState(
                EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
                artifact.ToRef(),
                null,
                null,
                null),
            owner.Id,
            actor.Id);

        context.WorkloadInstances.Add(placement);
        await context.SaveChangesAsync();

        return new DeliveryScenario
        {
            Actor = actor,
            Owner = owner,
            System = system,
            Component = component,
            Resource = resource,
            Artifact = artifact,
            Blueprint = blueprint,
            BlueprintVersion = blueprintVersion,
            ExecutionTarget = executionTarget,
            Environment = environment,
            EnvironmentVersion = environmentVersion,
            SlotInstance = environmentInstance,
            Placement = placement
        };
    }

    /// <summary>What an instance's module inputs are resolved with, over one context.</summary>
    internal static InstanceInputResolver Inputs(OrchestratorDbContext context) =>
        new(new EnvironmentRepository(context),
            new EnvironmentInstanceRepository(context),
            new ExecutionTargetRepository(context),
            new BlueprintRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new ArtifactRepository(context),
            new InstanceSpecRepository(context),
            new WorkloadInstanceRepository(context));

    /// <summary>The three repositories a workflow's subject can live in, as reach needs them.</summary>
    internal static SubjectRepositories Subjects(OrchestratorDbContext context) =>
        new(new ComponentRepository(context), new ResourceRepository(context), new EnvironmentInstanceRepository(context));

    /// <summary>Workflows read as a page reads them, for <paramref name="principal"/> or nobody in particular.</summary>
    internal static WorkflowDetailReader Details(OrchestratorDbContext context, ICurrentPrincipal? principal = null) =>
        new(new GroupExecutionRepository(context),
            new EnvironmentRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new InstanceSpecRepository(context),
            new ReleaseHoldCheck(new InstanceSpecRepository(context), new EnvironmentRepository(context)),
            Approvers(context),
            new ExecutionTargetRepository(context),
            new CredentialRepository(context),
            new BlueprintRepository(context),
            new ArtifactRepository(context),
            new UserReadStore(context),
            NextSteps(context),
            principal ?? new TestPrincipal(null));

    /// <summary>What decides the next step for a run and for a placement, over one context.</summary>
    internal static NextStepReader NextSteps(OrchestratorDbContext context) =>
        new(new GroupExecutionRepository(context),
            new WorkflowRepository(context),
            new WorkloadInstanceRepository(context),
            new EnvironmentRepository(context),
            Redeploy(context),
            PolicyCheck(context),
            PromotionPolicy(context));

    /// <summary>Whether a placement's version may be redeployed, over one context.</summary>
    internal static RedeployCheck Redeploy(OrchestratorDbContext context) =>
        new(new InstanceSpecRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new SoftwareSystemRepository(context),
            new BlueprintRepository(context),
            new EnvironmentRepository(context),
            new EnvironmentInstanceRepository(context),
            new PlacementRuleRepository(context),
            new WorkloadInstanceRepository(context),
            new ArtifactRepository(context),
            new GroupExecutionRepository(context),
            new WorkflowRepository(context));

    /// <summary>Which workflows a subject's Activity lists, for <paramref name="principal"/> or nobody in particular.</summary>
    internal static ActivitySubjectResolver ActivitySubjects(OrchestratorDbContext context, ICurrentPrincipal? principal = null) =>
        new(new BlueprintRepository(context), new SourceInterfaceRepository(context), new ArtifactRepository(context),
            principal ?? new TestPrincipal(null));

    /// <summary>Where people stand toward the owner of some work, and whether anybody but whoever asked may approve it.</summary>
    internal static ApproverCheck Approvers(OrchestratorDbContext context) =>
        new(new NotificationAudienceResolver(context, new GroupRepository(context)),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new EnvironmentInstanceRepository(context));

    /// <summary>What work at an instance is judged with, over one context.</summary>
    internal static InstancePolicyCheck PolicyCheck(OrchestratorDbContext context) =>
        new(new PolicyEvaluator(new PolicyRepository(context), NullLogger<PolicyEvaluator>.Instance),
            new PolicyRepository(context),
            new EnvironmentRepository(context),
            new ComponentRepository(context),
            new ArtifactRepository(context));

    /// <summary>
    /// The guardrails a fresh installation is seeded with — the production release and teardown guards among them,
    /// which is where "production waits for a second person" lives now.
    /// </summary>
    internal async Task SeedBuiltInPoliciesAsync(OrchestratorDbContext context)
    {
        foreach (var definition in BuiltInPolicies.GetDefaults(OwnerId))
            context.Policies.Add(definition.Materialize(ActorId));

        await context.SaveChangesAsync();
    }

    /// <summary>What a walk into a stop evaluates on-release policy with, over one context.</summary>
    internal static PromotionPolicyCheck PromotionPolicy(OrchestratorDbContext context) =>
        new(new PolicyEvaluator(new PolicyRepository(context), NullLogger<PolicyEvaluator>.Instance),
            new ComponentRepository(context),
            new ArtifactRepository(context));

    /// <summary>The blueprint version a rollout of this component pins — the scenario's one chart.</summary>
    internal EntityRef BlueprintVersionRef() =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, BlueprintVersion.Id);

    /// <summary>
    /// A preview of the scenario's slot, asked for by the actor: its workflow and the group execution that plans it,
    /// not yet added to any context.
    /// </summary>
    internal (DraftVersionPreviewWorkflow Preview, GroupExecution Execution) NewSlotPreview()
    {
        var preview = DraftVersionPreviewWorkflow.For(
            Environment.ToRef(),
            [
                new PreviewStepGroup(
                    InstanceType.Slot, EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, SlotInstance.Id),
                    Environment.ToRef(), SlotName, BlueprintToolType.Terraform, BlueprintVersionRef(),
                    EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, EnvironmentVersion.Id))
            ],
            EnvironmentVersion.ContentHash!,
            ActorId);

        return (preview, new GroupExecution(preview, preview.LatestAttempt!, preview.InstanceStepGroups.Single(), ActorId));
    }

    /// <summary>
    /// A on-release policy over everything asking for approvers from <paramref name="scope"/> before a release is
    /// walked anywhere — the only way a promotion waits for a person (ADR015). Returns the policy, which an approval
    /// names.
    /// </summary>
    internal async Task<Guid> SeedPromotionApprovalAsync(
        OrchestratorDatabase database,
        int approvers = 1,
        ApproverScope scope = ApproverScope.OwningGroupAndAbove,
        string name = "promotion-review")
    {
        var policy = TestData.Policy(OwnerId, ActorId, name, scope: PolicyScope.Everything);
        policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.OnRelease, null, null, null, ActorId,
            approvalRequirement: new PolicyApprovalRequirement(approvers, scope));

        database.Context.Policies.Add(policy);
        await database.Context.SaveChangesAsync();
        return policy.Id;
    }

    /// <summary>
    /// A published policy version, returned as the pair a <c>PolicyEvaluation</c> is built from — the
    /// evaluation reads phase, enforcement, and the rule summary off the version rather than being told them.
    /// </summary>
    internal async Task<(Policy Policy, PolicyVersion Version)> SeedPolicyAsync(
        OrchestratorDatabase database,
        PolicyEnforcement enforcement,
        string name = "must-sign")
    {
        var policy = TestData.Policy(OwnerId, ActorId, name, PolicyCategory.ReleaseGuard);
        var version = policy.PublishNewVersion(
            "1", enforcement, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true", "Artifacts must be signed.")],
            null, null, ActorId);

        database.Context.Policies.Add(policy);
        await database.Context.SaveChangesAsync();

        return (policy, version);
    }
}
