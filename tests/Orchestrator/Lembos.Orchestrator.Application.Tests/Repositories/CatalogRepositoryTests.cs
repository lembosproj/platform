using Lembos.Core.Catalog;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

/// <summary>
/// These exercise the mapping, not the aggregates — the domain tests already cover behaviour. What is at
/// risk here is everything EF does in between: whether a value object survives a round trip, whether a
/// unique index actually exists, and whether the ancestor walk terminates.
/// </summary>
[TestClass]
public class CatalogRepositoryTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: QualifiedName, CatalogMetadata, its tag list and its link list are four different mapping
    // strategies (owned type, owned type, converted JSON, converted JSON). A round trip through a second
    // context is the only way to prove all four without reading back the change tracker's copy.
    [TestMethod]
    public async Task BusinessDomain_RoundTripsEveryValueObject()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var domain = TestData.BusinessDomain(owner.Id, actor.Id);
        _database.Context.BusinessDomains.Add(domain);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.BusinessDomains.SingleAsync(candidate => candidate.Id == domain.Id);

        Assert.AreEqual("default", stored.Name.Namespace);
        Assert.AreEqual("payments", stored.Name.Name);
        Assert.AreEqual("default/payments", stored.Name.ToString());
        Assert.AreEqual(BusinessDomainType.Capability, stored.Type);
        Assert.AreEqual(BusinessDomainStatus.Active, stored.Status);
        Assert.AreEqual(owner.Id, stored.OwnerId);
        Assert.AreEqual("seeded", stored.Metadata.Description);
        Assert.AreSequenceEqual(["seed", "test"], [.. stored.Metadata.Tags]);
        Assert.HasCount(1, stored.Metadata.Links);
        Assert.AreEqual("https://example.test", stored.Metadata.Links[0].Url);
        Assert.AreEqual("docs", stored.Metadata.Links[0].Type);
    }

    // Why: the handler checks uniqueness too, but two callers racing would both pass that check. The
    // index is the only thing that actually holds the invariant.
    [TestMethod]
    public async Task BusinessDomain_DuplicateQualifiedName_IsRejectedByTheDatabase()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.BusinessDomains.Add(TestData.BusinessDomain(owner.Id, actor.Id, "payments"));
        await _database.Context.SaveChangesAsync();

        _database.Context.BusinessDomains.Add(TestData.BusinessDomain(owner.Id, actor.Id, "payments"));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    // Why: the same name in a different namespace is a different entity. If the unique index were on the
    // name alone, namespaces would be decorative.
    [TestMethod]
    public async Task BusinessDomain_SameNameInAnotherNamespace_IsAllowed()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.BusinessDomains.Add(new BusinessDomain(
            QualifiedName.In("retail", "payments"), owner.Id, BusinessDomainType.Capability,
            null, null, TestData.Metadata(), actor.Id));
        _database.Context.BusinessDomains.Add(new BusinessDomain(
            QualifiedName.In("logistics", "payments"), owner.Id, BusinessDomainType.Capability,
            null, null, TestData.Metadata(), actor.Id));

        await _database.Context.SaveChangesAsync();

        Assert.AreEqual(2, await _database.Context.BusinessDomains.CountAsync());
    }

    [TestMethod]
    public async Task BusinessDomainRepository_GetByQualifiedName_MatchesOnBothSegments()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.BusinessDomains.Add(new BusinessDomain(
            QualifiedName.In("retail", "payments"), owner.Id, BusinessDomainType.Capability,
            null, null, TestData.Metadata(), actor.Id));
        await _database.Context.SaveChangesAsync();

        var repository = new BusinessDomainRepository(_database.Context);

        Assert.IsNotNull(await repository.GetByQualifiedNameAsync(QualifiedName.In("retail", "payments")));
        Assert.IsNull(await repository.GetByQualifiedNameAsync(QualifiedName.In("logistics", "payments")));
    }

    // Why: every owned aggregate's authorization depends on this chain being complete and nearest-first.
    // A truncated chain silently denies access that should be allowed.
    [TestMethod]
    public async Task BusinessDomainRepository_GetAncestorIds_ReturnsChainNearestFirstIncludingSelf()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var area = TestData.BusinessDomain(owner.Id, actor.Id, "commerce", BusinessDomainType.BusinessArea);
        _database.Context.BusinessDomains.Add(area);
        await _database.Context.SaveChangesAsync();

        var capability = TestData.BusinessDomain(
            owner.Id, actor.Id, "checkout", BusinessDomainType.Capability, area.Id, BusinessDomainType.BusinessArea);
        _database.Context.BusinessDomains.Add(capability);
        await _database.Context.SaveChangesAsync();

        var repository = new BusinessDomainRepository(_database.Context);
        var chain = await repository.GetAncestorIdsAsync(capability.Id);

        Assert.AreSequenceEqual([capability.Id, area.Id], [.. chain]);
    }

    [TestMethod]
    public async Task BusinessDomainRepository_HasChildDomains_ReflectsTheParentEdge()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var area = TestData.BusinessDomain(owner.Id, actor.Id, "commerce", BusinessDomainType.BusinessArea);
        _database.Context.BusinessDomains.Add(area);
        await _database.Context.SaveChangesAsync();

        var repository = new BusinessDomainRepository(_database.Context);
        Assert.IsFalse(await repository.HasChildDomainsAsync(area.Id));

        _database.Context.BusinessDomains.Add(TestData.BusinessDomain(
            owner.Id, actor.Id, "checkout", BusinessDomainType.Capability, area.Id, BusinessDomainType.BusinessArea));
        await _database.Context.SaveChangesAsync();

        Assert.IsTrue(await repository.HasChildDomainsAsync(area.Id));
    }

    // Why: dependencies are a converted JSON column holding an enum plus an EntityRef. If either half of
    // the conversion is wrong the collection comes back empty rather than failing, so the count alone
    // would not catch it — the target has to be inspected.
    [TestMethod]
    public async Task Component_RoundTripsItsDependencyGraph()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();

        var apiId = Guid.CreateVersion7();
        var resourceId = Guid.CreateVersion7();
        var component = TestData.Component(owner.Id, actor.Id, system.Id, dependencies:
        [
            CatalogDependency.Provides(apiId),
            CatalogDependency.OnResource(resourceId)
        ]);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Components.SingleAsync(candidate => candidate.Id == component.Id);

        Assert.HasCount(2, stored.Dependencies);
        var provided = stored.ProvidedApis.Single();
        Assert.AreEqual(CatalogDependencyType.Provides, provided.Type);
        Assert.AreEqual("api", provided.Target.Type);
        Assert.AreEqual(apiId, provided.Target.Id);
        var dependsOn = stored.DependsOn.Single();
        Assert.AreEqual("resource", dependsOn.Target.Type);
        Assert.AreEqual(resourceId, dependsOn.Target.Id);
    }

    // Why: LifecycleStage is a closed set stored as its string value. A converter that wrote the type
    // name instead would round-trip a null and only fail much later, in a policy that matches on it.
    [TestMethod]
    public async Task Component_RoundTripsLifecycleAsItsClosedSetValue()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();

        var component = TestData.Component(owner.Id, actor.Id, system.Id, lifecycle: LifecycleStage.Beta);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Components.SingleAsync(candidate => candidate.Id == component.Id);

        Assert.AreEqual(LifecycleStage.Beta, stored.Lifecycle);
        Assert.AreEqual("beta", stored.Lifecycle.Value);
    }

    // Why: the component hierarchy uses the same passed-in-ancestors pattern as groups and domains, and
    // the walk is shared code — if it regressed, cycle checks across three aggregates would go quiet.
    [TestMethod]
    public async Task ComponentRepository_GetAncestorIds_ClimbsTheParentChain()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();

        var root = TestData.Component(owner.Id, actor.Id, system.Id, "gateway");
        _database.Context.Components.Add(root);
        await _database.Context.SaveChangesAsync();

        var child = new Component(
            QualifiedName.Default("gateway-worker"), owner.Id, Guid.CreateVersion7(),
            BlueprintType.Component,
            LifecycleStage.Production, root.Id, system.Id, null, TestData.Metadata(), actor.Id);
        _database.Context.Components.Add(child);
        await _database.Context.SaveChangesAsync();

        var repository = new ComponentRepository(_database.Context);
        var chain = await repository.GetAncestorIdsAsync(child.Id);

        Assert.AreSequenceEqual([child.Id, root.Id], [.. chain]);
    }

    // Why: a component must belong to a system that exists. Without the FK, a system could be renamed or
    // removed out from under a component and nothing would notice until a deployment resolved nothing.
    [TestMethod]
    public async Task Component_WithUnknownSoftwareSystem_IsRejectedByTheForeignKey()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.Components.Add(TestData.Component(owner.Id, actor.Id, Guid.CreateVersion7()));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    // Why: spec versions are inside the Api aggregate, and a duplicate tag would make "pinned to 2.0.0"
    // ambiguous — the one thing a pinned reference must never be.
    [TestMethod]
    public async Task Api_DuplicateSpecVersionTag_IsRejectedByTheDatabase()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var api = TestData.Api(owner.Id, actor.Id);
        api.PublishSpecVersion("1.0.0", "openapi: 3.0.0", "application/yaml", null, null, actor.Id);
        _database.Context.Apis.Add(api);
        await _database.Context.SaveChangesAsync();

        await using var second = _database.NewContext();
        var reloaded = await second.Apis.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == api.Id);
        // Bypasses the aggregate's own duplicate check to prove the index holds independently.
        second.ApiSpecVersions.Add(new Lembos.Orchestrator.Domain.Aggregates.Catalog.Apis.ApiSpecVersion(
            reloaded.Id, "1.0.0", "openapi: 3.0.0", "application/yaml", null, null, actor.Id));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    [TestMethod]
    public async Task ApiRepository_Get_IncludesVersionsBecauseTheyAreInsideTheAggregate()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var api = TestData.Api(owner.Id, actor.Id);
        api.PublishSpecVersion("1.0.0", "spec", "application/yaml", null, null, actor.Id);
        api.DraftSpecVersion("2.0.0", "spec2", "application/yaml", null, null, actor.Id);
        _database.Context.Apis.Add(api);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new ApiRepository(reading);
        var stored = await repository.GetAsync(api.Id);

        Assert.IsNotNull(stored);
        Assert.HasCount(2, stored.Versions);
        Assert.AreEqual("1.0.0", stored.LatestPublished?.VersionTag);
    }
}
