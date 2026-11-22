using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

/// <summary>
/// Adding a child to an <em>already-persisted</em> parent, for every aggregate that has children.
/// <para>
/// This shape has its own test class because it fails in a way nothing else catches. Every entity assigns
/// its own <c>Guid</c> id, and EF's convention treats a Guid key as store-generated — so it uses "is the key
/// set?" to decide Added versus Modified, concludes an already-keyed child is an existing row, and issues an
/// UPDATE affecting nothing. A test that creates the parent and the child together never sees it: explicitly
/// adding the root marks the whole graph Added.
/// </para>
/// <para>
/// Publishing a second version of a live Api, Blueprint or Policy is exactly this shape, which is the most
/// ordinary thing any of them will ever be asked to do.
/// </para>
/// </summary>
[TestClass]
public class DomainAssignedKeyTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    [TestMethod]
    public async Task PublishingASecondApiSpecVersionOnAPersistedApi_Succeeds()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var api = TestData.Api(owner.Id, actor.Id);
        api.PublishSpecVersion("1.0.0", "spec", "application/yaml", null, null, actor.Id);
        _database.Context.Apis.Add(api);
        await _database.Context.SaveChangesAsync();

        // Second version added to a parent that already exists in the database.
        api.PublishSpecVersion("2.0.0", "spec2", "application/yaml", null, null, actor.Id);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Apis.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == api.Id);

        Assert.HasCount(2, stored.Versions);
        Assert.AreEqual("2.0.0", stored.LatestPublished?.VersionTag);
    }

    [TestMethod]
    public async Task PublishingASecondBlueprintVersionOnAPersistedBlueprint_Succeeds()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id);
        blueprint.PublishNewVersion("1.0.0", TestData.Source(), null, null, null, null, null, actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        blueprint.PublishNewVersion("2.0.0", TestData.Source(), null, null, null, null, null, actor.Id);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Blueprints.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == blueprint.Id);

        Assert.HasCount(2, stored.Versions);
    }

    [TestMethod]
    public async Task PublishingASecondPolicyVersionOnAPersistedPolicy_Succeeds()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var policy = TestData.Policy(owner.Id, actor.Id);
        policy.PublishNewVersion("1", PolicyEnforcement.Warn, PolicyEvaluationPhase.PreDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")], null, null, actor.Id);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        policy.PublishNewVersion("2", PolicyEnforcement.Enforce, PolicyEvaluationPhase.PreDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")], null, null, actor.Id);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Policies.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == policy.Id);

        Assert.HasCount(2, stored.Versions);
        // Publishing a newer version deprecates the previous one, so the effective version moves forward.
        Assert.AreEqual("2", stored.EffectiveVersion?.VersionTag);
    }

    // Why: adding a slot is now publishing a version, and the new version has to land on an environment
    // whose id was assigned by the domain rather than by the database. A key generated on insert would make
    // the version rows point at nothing.
    [TestMethod]
    public async Task PublishingASlotBearingVersionOnAPersistedEnvironment_Succeeds()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = new Domain.Aggregates.Delivery.Environments.Environment(
            Domain.SeedWork.QualifiedName.Default("prod"),
            EnvironmentType.Shared,
            Domain.Aggregates.Delivery.Environments.EnvironmentStage.Production,
            owner.Id, null, actor.Id);
        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            Hosting.On(Domain.SeedWork.EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())), null, false,
            [
                new Domain.Aggregates.Delivery.Environments.SlotDefinition(
                    "de",
                    [new Domain.Aggregates.Delivery.Environments.SlotDimension("country", "DE")])
            ],
            null, null, "seeded", actor.Id);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Environments.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == environment.Id);

        Assert.AreEqual("de", stored.Slots.Single().Name);
    }
}
