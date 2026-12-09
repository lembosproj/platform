using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// The governance guardrails seeded on startup, with well-known ids so other services can refer to them.
/// </summary>
public static class BuiltInPolicies
{
    public static readonly Guid ProductionReleaseGuardId = Guid.Parse("00000000-0000-0000-0000-000000000401");
    public static readonly Guid ProductionTeardownGuardId = Guid.Parse("00000000-0000-0000-0000-000000000402");
    public static readonly Guid ResourceTeardownGuardId = Guid.Parse("00000000-0000-0000-0000-000000000403");
    public static readonly Guid SignedArtifactGuardId = Guid.Parse("00000000-0000-0000-0000-000000000404");

    public const string BuiltInNamespace = "lembos";
    public const string InitialVersionTag = "1.0.0";

    public const string ProductionReleaseGuardName = "production-release-guard";
    public const string ProductionTeardownGuardName = "production-teardown-guard";
    public const string SignedArtifactGuardName = "signed-artifact-guard";
    public const string ResourceTeardownGuardName = "resource-teardown-guard";

    public static IReadOnlyList<PolicySeedDefinition> GetDefaults(Guid ownerId) =>
    [
        new(
            ProductionReleaseGuardId,
            QualifiedName.In(BuiltInNamespace, ProductionReleaseGuardName),
            "Require a second person to agree before anything is built or changed in production.",
            ownerId,
            PolicyCategory.ReleaseGuard,
            // Work at every instance, whatever it realises: a component, a resource, an environment or a slot level.
            PolicyScope.Everything,
            PolicyEvaluationPhase.BeforeDeploy,
            PolicyEnforcement.Enforce,
            Rules: [],
            Conditions:
            [
                PolicyRule.Equals(PolicyFact.EnvironmentStage, EnvironmentStage.Production.Value),
                PolicyRule.Equals(PolicyFact.InstanceOperation, PolicyFact.ValueOf(InstanceOperation.Apply))
            ],
            // States the requirement without naming anyone: RBAC and ownership decide who satisfies it, and the
            // requester never can.
            Approval: new PolicyApprovalRequirement(1)),

        new(
            ProductionTeardownGuardId,
            QualifiedName.In(BuiltInNamespace, ProductionTeardownGuardName),
            "Prevent accidental teardown of anything in production.",
            ownerId,
            PolicyCategory.EnvironmentLifecycle,
            PolicyScope.Everything,
            PolicyEvaluationPhase.BeforeTeardown,
            PolicyEnforcement.Enforce,
            Rules: [],
            Conditions: [PolicyRule.Equals(PolicyFact.EnvironmentStage, EnvironmentStage.Production.Value)],
            Approval: new PolicyApprovalRequirement(2)),

        // Taking a resource away takes its data with it, wherever it is — so a second person agrees to every one,
        // as to a production build (ADR012). Retention decides whether it may happen at all; this decides who
        // has to look first.
        new(
            ResourceTeardownGuardId,
            QualifiedName.In(BuiltInNamespace, ResourceTeardownGuardName),
            "Require a second person to agree before a resource and its data are destroyed.",
            ownerId,
            PolicyCategory.EnvironmentLifecycle,
            PolicyScope.ForTypes(CatalogEntityTypes.Resource),
            PolicyEvaluationPhase.BeforeTeardown,
            PolicyEnforcement.Enforce,
            Rules: [],
            Conditions: [PolicyRule.Equals(PolicyFact.InstanceType, PolicyFact.ValueOf(InstanceType.Resource))],
            Approval: new PolicyApprovalRequirement(1)),

        new(
            SignedArtifactGuardId,
            QualifiedName.In(BuiltInNamespace, SignedArtifactGuardName),
            "Require a signed artifact before anything reaches production.",
            ownerId,
            PolicyCategory.RuntimeSecurityPosture,
            PolicyScope.ForTypes(CatalogEntityTypes.Component),
            PolicyEvaluationPhase.BeforeDeploy,
            // Seeded as Warn rather than Enforce: signing is a capability an organization
            // adopts over time, and a brand-new platform that hard-blocked every unsigned
            // artifact would be unusable on day one. Tightening it to Enforce is then a
            // deliberate, versioned act rather than a default nobody chose.
            PolicyEnforcement.Warn,
            Rules:
            [
                PolicyRule.Equals(
                    PolicyFact.ArtifactIsSigned, "true",
                    "Production artifacts should carry a verifiable signature.")
            ],
            Conditions: [PolicyRule.Equals(PolicyFact.EnvironmentStage, EnvironmentStage.Production.Value)])
    ];
}

/// <summary>
/// A seeded policy: the aggregate's stable identity, plus the rules and enforcement of its initial version.
/// </summary>
public sealed record PolicySeedDefinition(
    Guid Id,
    QualifiedName Name,
    string? Description,
    Guid OwnerId,
    PolicyCategory Category,
    PolicyScope Scope,
    PolicyEvaluationPhase EvaluationPhase,
    PolicyEnforcement Enforcement,
    IReadOnlyList<PolicyRule> Rules,
    IReadOnlyList<PolicyRule>? Conditions = null,
    PolicyApprovalRequirement? Approval = null)
{
    /// <summary>
    /// Builds the aggregate and publishes its initial version in one call, so a seeder cannot leave behind a policy
    /// with no version.
    /// </summary>
    public Policy Materialize(Guid? createdById = null)
    {
        var policy = Policy.CreateSeeded(Id, Name, OwnerId, Category, Scope, Description, createdById);

        policy.PublishNewVersion(
            BuiltInPolicies.InitialVersionTag,
            Enforcement,
            EvaluationPhase,
            Rules,
            externalEvaluatorRef: null,
            description: "Seeded on startup.",
            publishedByUserId: createdById,
            conditions: Conditions,
            approvalRequirement: Approval);

        return policy;
    }
}
