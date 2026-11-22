using Lembos.Core.Catalog;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;

namespace Lembos.Orchestrator.Application.Tests.Fixtures;

/// <summary>
/// Builders for the aggregates these tests persist. Every catalog entity needs an owning Group and most
/// need a User, so those are created together — a test that forgets one gets a foreign-key error rather
/// than a mapping bug, which is why the helpers always seed the pair.
/// </summary>
internal static class TestData
{
    /// <summary>
    /// An actor and the group that owns what they act on, <em>with the membership between them</em>.
    /// </summary>
    /// <remarks>
    /// The membership is the point. Ownership reach is resolved from the Orchestrator's own tables rather than
    /// from a token claim, so a principal the fixture merely <em>says</em> is in a group reaches nothing —
    /// which is what these tests used to assert against, and why the reach wiring could be broken in
    /// production while the suite stayed green. Arranged here so that every test dispatching
    /// through the pipeline exercises the real resolution.
    /// </remarks>
    internal static (User Actor, Group Owner) SeedPrincipals(OrchestratorDbContext context, string suffix = "")
    {
        var actor = new User($"Ada Lovelace{suffix}", $"ada{suffix}@example.test");
        var owner = new Group($"platform{suffix}");
        owner.AddMember(actor, actor.Id);
        context.Users.Add(actor);
        context.Groups.Add(owner);
        context.SaveChanges();
        return (actor, owner);
    }

    internal static CatalogMetadata Metadata(
        string? description = "seeded",
        IEnumerable<string>? tags = null,
        IEnumerable<EntityLink>? links = null) =>
        new(description, tags ?? ["seed", "test"], links ?? [new EntityLink("https://example.test", "Docs", null, "docs")]);

    internal static BusinessDomain BusinessDomain(
        Guid ownerId,
        Guid actorId,
        string name = "payments",
        BusinessDomainType type = BusinessDomainType.Capability,
        Guid? parentId = null,
        BusinessDomainType? parentType = null) =>
        new(QualifiedName.Default(name), ownerId, type, parentId,
            parentType ?? (parentId is null ? null : BusinessDomainType.BusinessArea), Metadata(), actorId);

    internal static SoftwareSystem SoftwareSystem(
        Guid ownerId,
        Guid actorId,
        string name = "checkout",
        Guid? businessDomainId = null) =>
        new(QualifiedName.Default(name), ownerId, businessDomainId, Metadata(), actorId);

    internal static Component Component(
        Guid ownerId,
        Guid actorId,
        Guid softwareSystemId,
        string name = "checkout-api",
        Guid? blueprintId = null,
        LifecycleStage? lifecycle = null,
        IEnumerable<CatalogDependency>? dependencies = null) =>
        new(QualifiedName.Default(name), ownerId, blueprintId ?? Guid.CreateVersion7(), BlueprintType.Component,
            lifecycle ?? LifecycleStage.Production, null, softwareSystemId, dependencies, Metadata(), actorId);

    internal static Resource Resource(
        Guid ownerId,
        Guid actorId,
        Guid softwareSystemId,
        string name = "checkout-db",
        Guid? blueprintId = null) =>
        new(QualifiedName.Default(name), ownerId, blueprintId ?? Guid.CreateVersion7(), BlueprintType.Resource,
            softwareSystemId, null, Metadata(), actorId);

    internal static Api Api(
        Guid ownerId,
        Guid actorId,
        string name = "checkout-v1",
        Guid? softwareSystemId = null,
        ApiType type = ApiType.OpenApi) =>
        new(QualifiedName.Default(name), ownerId, type, LifecycleStage.Production, softwareSystemId,
            Metadata(), actorId);

    internal static BlueprintArtifactSource Source(string? digest = null) =>
        new OciSource("ghcr.io/lembos/charts", "web-service", "1.4.2", null, digest);

    internal static Blueprint Blueprint(
        Guid ownerId,
        Guid actorId,
        string name = "web-service",
        BlueprintType type = BlueprintType.Component,
        BlueprintToolType tool = BlueprintToolType.Helm) =>
        Domain.Aggregates.Infrastructure.Blueprints.Blueprint.For(
            type, QualifiedName.Default(name), tool, ownerId, "seeded blueprint", actorId);

    /// <summary>A component's or resource's blueprint, for a test that drafts a version's whole content at once.</summary>
    internal static WorkloadBlueprint WorkloadBlueprint(
        Guid ownerId,
        Guid actorId,
        string name = "web-service",
        BlueprintType type = BlueprintType.Component,
        BlueprintToolType tool = BlueprintToolType.Helm) =>
        Domain.Aggregates.Infrastructure.Blueprints.WorkloadBlueprint.Of(Blueprint(ownerId, actorId, name, type, tool));

    /// <summary>A landing zone, for a test that drafts what only an environment blueprint holds.</summary>
    internal static EnvironmentBlueprint EnvironmentBlueprint(
        Guid ownerId,
        Guid actorId,
        string name = "landing-zone",
        BlueprintToolType tool = BlueprintToolType.Terraform) =>
        new(QualifiedName.Default(name), tool, ownerId, "seeded blueprint", actorId);

    internal static ArtifactProvenance Provenance(string commit = "abc123def4567890abc123def4567890abc12345") =>
        new("github.com/lembos/checkout", commit, "refs/heads/main", "run/42");

    internal static Artifact Artifact(
        Guid ownerId,
        Guid actorId,
        Guid componentId,
        string digest = "sha256:" + "a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90",
        string repository = "ghcr.io/lembos/checkout",
        string? tag = "1.4.2") =>
        new(EntityRef.To(CatalogEntityTypes.Component, componentId),
            repository, digest, tag, Provenance(), ownerId, actorId);

    /// <summary>A credential a target of <paramref name="type"/> can name, owned by <paramref name="ownerId"/>.</summary>
    internal static Credential TargetCredential(
        Guid ownerId,
        Guid actorId,
        ExecutionTargetType type = ExecutionTargetType.AwsAccount,
        string name = "aws-keys") =>
        Credential.Register(QualifiedName.Default(name),
            type is ExecutionTargetType.AwsAccount ? new AwsAccessKeyIdentity("AKIAEXAMPLE") : new KubeTokenIdentity("https://k8s.example.test:6443"),
            new ProtectedSecret("ciphertext", "test", DateTimeOffset.UtcNow),
            ownerId,
            "seeded credential",
            actorId);

    /// <param name="credential">What it names; one of its own, owned beside it, when not given.</param>
    internal static ExecutionTarget ExecutionTarget(
        Guid ownerId,
        Guid actorId,
        string name = "aws-prod",
        ExecutionTargetType type = ExecutionTargetType.AwsAccount,
        IEnumerable<string>? capabilities = null,
        Credential? credential = null) =>
        Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets.ExecutionTarget.Register(
            QualifiedName.Default(name),
            // Pointed at an emulator, which is what a seeded target is: a real one is connected by a
            // person and its material never lives in a fixture.
            ExecutionTargetConnection.For(type, "000000000000", "http://localhost:4566", usePathStyle: true),
            // The credential has to suit the type, which the aggregate enforces — so the fixture picks
            // rather than hard-coding one and only working for accounts.
            credential ?? TargetCredential(ownerId, actorId, type), [ownerId],
            ownerId,
            "seeded target",
            capabilities ?? ["hardened-runtime"],
            stateStore: null,
            actorId);

    internal static Policy Policy(
        Guid ownerId,
        Guid actorId,
        string name = "signed-artifacts",
        PolicyCategory category = PolicyCategory.ReleaseGuard,
        PolicyScope? scope = null) =>
        new(QualifiedName.Default(name), ownerId, category, scope, "seeded policy", actorId);

    internal static PlacementRule PlacementRule(
        Guid ownerId,
        Guid actorId,
        string name = "prod-anything",
        WorkloadSelector? workload = null,
        EnvironmentSelector? environment = null,
        PlacementMode mode = PlacementMode.Allow,
        IEnumerable<SlotRef>? allowedSlots = null,
        int priority = 100) =>
        new(QualifiedName.Default(name), ownerId,
            workload ?? WorkloadSelector.Any,
            environment ?? new EnvironmentSelector(null, null, EnvironmentStage.Production),
            mode,
            // No restriction unless a test is about one — the ordinary shape of a rule, and the only
            // shape a Deny may take, since nothing it turns away has slots to restrict.
            mode == PlacementMode.Deny ? null : allowedSlots,
            priority, "seeded rule", actorId);

    internal static Role Role(string name = "reviewer", IEnumerable<Lembos.Core.Authorization.Permission>? permissions = null) =>
        new(name, "seeded role", permissions ?? [
            Core.Authorization.Permission.CatalogComponentsRead,
            Core.Authorization.Permission.CatalogComponentsWrite
        ]);
}
