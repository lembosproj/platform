using GreenDonut.Data;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;

namespace Lembos.Orchestrator.Application.Tests.ReadStores;

/// <summary>
/// Read stores are where ADR003's separation is either real or nominal. These check the two things that
/// can silently go wrong: a projection that drops a value object, and paging or filtering that answers a
/// different question than the caller asked.
/// </summary>
[TestClass]
public class CatalogReadStoreTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: the detail projection has to carry the whole value-object payload. A store that returned the
    // scalars but lost tags and links would look correct in a list view and be wrong on every detail page.
    [TestMethod]
    public async Task BusinessDomainReadStore_GetById_ProjectsMetadataAndAudit()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var domain = TestData.BusinessDomain(owner.Id, actor.Id);
        _database.Context.BusinessDomains.Add(domain);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);
        var response = await store.GetByIdAsync(domain.Id);

        Assert.IsNotNull(response);
        Assert.AreEqual("default/payments", response.QualifiedName);
        Assert.AreEqual("default", response.Namespace);
        Assert.AreEqual(BusinessDomainType.Capability, response.Type);
        Assert.AreEqual(BusinessDomainStatus.Active, response.Status);
        Assert.AreEqual(owner.Id, response.OwnerId);
        Assert.AreEqual("seeded", response.Metadata.Description);
        Assert.AreSequenceEqual(["seed", "test"], [.. response.Metadata.Tags]);
        Assert.HasCount(1, response.Metadata.Links);
        // The audit slot resolves the actor's name, which is a join the projection has to make.
        Assert.AreEqual(actor.Id, response.Audit.CreatedBy?.Id);
        Assert.AreEqual("Ada Lovelace", response.Audit.CreatedBy?.Name);
        Assert.AreEqual(1, response.Audit.ConcurrencyToken);
    }

    // ── Dependents ──

    // Why: an edge is written on the dependent, so from the target's row nobody could say who used it — the
    // resource page drew half a graph. This is the other half, read from every dependent's own declaration.
    [TestMethod]
    public async Task CatalogDependentReadStore_FindsWhatDeclaresADependencyOnATarget()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);

        var database = TestData.Resource(owner.Id, actor.Id, system.Id, "checkout-db");
        var cache = TestData.Resource(owner.Id, actor.Id, system.Id, "checkout-cache");
        var api = TestData.Api(owner.Id, actor.Id, "checkout-v1", system.Id);
        _database.Context.Resources.AddRange(database, cache);
        _database.Context.Apis.Add(api);

        // Two components on the database, one of them also providing the API; the cache depends on the database too.
        var checkout = TestData.Component(owner.Id, actor.Id, system.Id, "checkout-api",
            dependencies: [CatalogDependency.OnResource(database.Id), CatalogDependency.Provides(api.Id)]);
        var billing = TestData.Component(owner.Id, actor.Id, system.Id, "billing",
            dependencies: [CatalogDependency.OnResource(database.Id), CatalogDependency.Consumes(api.Id)]);
        var unrelated = TestData.Component(owner.Id, actor.Id, system.Id, "search");
        _database.Context.Components.AddRange(checkout, billing, unrelated);
        cache.ReplaceDependencies([CatalogDependency.OnResource(database.Id)], actor.Id);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new CatalogDependentReadStore(reading);
        var dependents = await store.GetDependentsAsync([database.Id, api.Id, cache.Id]);

        // The database: two components and a resource, each saying how it depends.
        Assert.AreSequenceEqual(
            ["billing", "checkout-api", "checkout-cache"],
            [.. dependents[database.Id].Select(dependent => dependent.SourceQualifiedName.Split('/').Last())]);
        Assert.IsTrue(dependents[database.Id].All(dependent => dependent.Type == "DependsOn"));
        Assert.AreEqual("resource", dependents[database.Id].Single(d => d.SourceId == cache.Id).SourceType);
        Assert.AreEqual("component", dependents[database.Id].Single(d => d.SourceId == billing.Id).SourceType);

        // The API: its provider and its consumer, told apart by the relation.
        Assert.AreEqual("Provides", dependents[api.Id].Single(d => d.SourceId == checkout.Id).Type);
        Assert.AreEqual("Consumes", dependents[api.Id].Single(d => d.SourceId == billing.Id).Type);

        // Nothing depends on the cache, and an absent key is how that is said.
        Assert.IsFalse(dependents.ContainsKey(cache.Id));
    }

    // Why: the status travels with the edge so a page can mark a dependent that is already retired — a
    // decommission blocked by something archived reads very differently from one blocked by something live.
    [TestMethod]
    public async Task CatalogDependentReadStore_CarriesTheDependentsStatus()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        var database = TestData.Resource(owner.Id, actor.Id, system.Id);
        _database.Context.Resources.Add(database);
        _database.Context.Components.Add(TestData.Component(owner.Id, actor.Id, system.Id,
            dependencies: [CatalogDependency.OnResource(database.Id)]));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var dependents = await new CatalogDependentReadStore(reading).GetDependentsAsync([database.Id]);

        Assert.AreEqual("Active", dependents[database.Id].Single().SourceStatus);
    }

    [TestMethod]
    public async Task BusinessDomainReadStore_GetById_ForAnUnknownId_ReturnsNull()
    {
        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);

        Assert.IsNull(await store.GetByIdAsync(Guid.CreateVersion7()));
    }

    [TestMethod]
    public async Task BusinessDomainReadStore_GetByName_MatchesNamespaceAndName()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.BusinessDomains.Add(new BusinessDomain(
            QualifiedName.In("retail", "payments"), owner.Id, BusinessDomainType.Capability,
            null, null, TestData.Metadata(), actor.Id));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);

        Assert.IsNotNull(await store.GetByNameAsync(QualifiedName.In("retail", "payments")));
        Assert.IsNull(await store.GetByNameAsync(QualifiedName.In("logistics", "payments")));
    }

    // Why: TotalCount must describe the filter, not the page. Counting the rows read would make every paged list claim
    // there was nothing more to fetch, and a pager count one page.
    [TestMethod]
    public async Task BusinessDomainReadStore_List_CountsTheFilterNotThePage()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        for (var index = 0; index < 7; index++)
        {
            _database.Context.BusinessDomains.Add(
                TestData.BusinessDomain(owner.Id, actor.Id, $"domain-{index}"));
        }
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);
        var page = await store.ListAsync(new ListBusinessDomainsFilter(), new PagingArguments(3));

        Assert.HasCount(3, page.Items);
        Assert.AreEqual(7, page.TotalCount);
        Assert.AreEqual(1, page.Index);
        Assert.IsTrue(page.HasNextPage);
    }

    [TestMethod]
    public async Task BusinessDomainReadStore_List_LastPageReportsNoMore()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        for (var index = 0; index < 5; index++)
        {
            _database.Context.BusinessDomains.Add(
                TestData.BusinessDomain(owner.Id, actor.Id, $"domain-{index}"));
        }
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);
        var first = await store.ListAsync(new ListBusinessDomainsFilter(), new PagingArguments(2));
        var page = await store.ListAsync(
            new ListBusinessDomainsFilter(), new PagingArguments(2, after: first.CreateCursor(first.Entries[^1], 1)));

        Assert.AreEqual(3, page.Index);
        Assert.HasCount(1, page.Items);
        Assert.AreEqual(5, page.TotalCount);
        Assert.IsFalse(page.HasNextPage);
    }

    // Why: an unbounded page size is a denial-of-service against your own database. The ceiling is the
    // contract's own constant so the API and the store cannot disagree about it.
    [TestMethod]
    public async Task BusinessDomainReadStore_List_ClampsAnOversizedPageRequest()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        for (var index = 0; index < KeysetPages.MaxPageSize + 5; index++)
            _database.Context.BusinessDomains.Add(TestData.BusinessDomain(owner.Id, actor.Id, $"domain-{index}"));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);
        var page = await store.ListAsync(new ListBusinessDomainsFilter(), new PagingArguments(100_000));

        Assert.HasCount(KeysetPages.MaxPageSize, page.Items);
        Assert.IsTrue(page.HasNextPage);
    }

    [TestMethod]
    public async Task BusinessDomainReadStore_List_FiltersByTypeStatusAndParent()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var area = TestData.BusinessDomain(owner.Id, actor.Id, "commerce", BusinessDomainType.BusinessArea);
        _database.Context.BusinessDomains.Add(area);
        await _database.Context.SaveChangesAsync();

        var capability = TestData.BusinessDomain(
            owner.Id, actor.Id, "checkout", BusinessDomainType.Capability, area.Id, BusinessDomainType.BusinessArea);
        var archived = TestData.BusinessDomain(owner.Id, actor.Id, "legacy");
        archived.Archive(actor.Id);
        _database.Context.BusinessDomains.AddRange(capability, archived);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);

        var byType = await store.ListAsync(new ListBusinessDomainsFilter(Type: "BusinessArea"), Everything);
        Assert.AreEqual(1, byType.TotalCount);
        Assert.AreEqual(area.Id, byType.Items.Single().Id);

        var byStatus = await store.ListAsync(new ListBusinessDomainsFilter(Status: "Archived"), Everything);
        Assert.AreEqual(1, byStatus.TotalCount);
        Assert.AreEqual(archived.Id, byStatus.Items.Single().Id);

        var byParent = await store.ListAsync(new ListBusinessDomainsFilter(ParentBusinessDomainId: area.Id), Everything);
        Assert.AreEqual(1, byParent.TotalCount);
        Assert.AreEqual(capability.Id, byParent.Items.Single().Id);
    }

    // Why: a filter that skipped a value it could not read returned every row, so a client that sent a value the API
    // returns elsewhere, or a typo, was told everything matched. The value is refused, naming the accepted ones.
    [TestMethod]
    public async Task BusinessDomainReadStore_List_RefusesAnUnknownStatusFilter_AndAcceptsTheApisOwnName()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.BusinessDomains.Add(TestData.BusinessDomain(owner.Id, actor.Id));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => store.ListAsync(new ListBusinessDomainsFilter(Status: "not-a-status"), Everything));
        var active = await store.ListAsync(new ListBusinessDomainsFilter(Status: "ACTIVE"), Everything);

        Assert.Contains("ACTIVE", refused.Message);
        Assert.AreEqual(1, active.TotalCount);
    }

    [TestMethod]
    public async Task BusinessDomainReadStore_List_SearchesNameAndDescription()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.BusinessDomains.Add(new BusinessDomain(
            QualifiedName.Default("payments"), owner.Id, BusinessDomainType.Capability, null, null,
            new CatalogMetadata("handles money", null, null), actor.Id));
        _database.Context.BusinessDomains.Add(new BusinessDomain(
            QualifiedName.Default("logistics"), owner.Id, BusinessDomainType.Capability, null, null,
            new CatalogMetadata("moves parcels", null, null), actor.Id));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BusinessDomainReadStore(reading);

        Assert.AreEqual(1, (await store.ListAsync(new ListBusinessDomainsFilter(Search: "paym"), Everything)).TotalCount);
        Assert.AreEqual(1, (await store.ListAsync(new ListBusinessDomainsFilter(Search: "parcels"), Everything)).TotalCount);
        Assert.AreEqual(0, (await store.ListAsync(new ListBusinessDomainsFilter(Search: "nothing"), Everything)).TotalCount);
    }

    // Why: the component detail projection carries the dependency graph through a converted JSON column.
    // Losing it would make the catalog graph look empty rather than fail.
    [TestMethod]
    public async Task ComponentReadStore_GetById_ProjectsDependenciesAndLifecycle()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();

        var apiId = Guid.CreateVersion7();
        var component = TestData.Component(owner.Id, actor.Id, system.Id, lifecycle: LifecycleStage.Beta,
            dependencies: [CatalogDependency.Consumes(apiId)]);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ComponentReadStore(reading);
        var response = await store.GetByIdAsync(component.Id);

        Assert.IsNotNull(response);
        Assert.AreEqual("beta", response.Lifecycle);
        Assert.AreEqual(component.BlueprintId, response.BlueprintId);
        Assert.AreEqual(system.Id, response.SoftwareSystemId);
        Assert.HasCount(1, response.Dependencies);
        Assert.AreEqual("Consumes", response.Dependencies[0].Type);
        Assert.AreEqual("api", response.Dependencies[0].TargetType);
        Assert.AreEqual(apiId, response.Dependencies[0].TargetId);
    }

    // Why: "mine" is the reader's groups, so a list filtered by them holds only what those groups own — and an
    // empty list of groups is somebody in none, whose "mine" is nothing rather than the whole platform.
    [TestMethod]
    public async Task ComponentReadStore_List_FiltersByOwners_AndNoOwnersMatchesNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var (_, otherOwner) = TestData.SeedPrincipals(_database.Context, "-other");
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();

        _database.Context.Components.Add(TestData.Component(owner.Id, actor.Id, system.Id, "mine"));
        _database.Context.Components.Add(TestData.Component(otherOwner.Id, actor.Id, system.Id, "theirs"));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ComponentReadStore(reading);

        var mine = await store.ListAsync(new ListComponentsFilter(OwnerIds: [owner.Id]), Everything);
        Assert.AreEqual(1, mine.TotalCount);
        Assert.AreEqual(owner.Id, mine.Items.Single().OwnerId);

        Assert.AreEqual(2, (await store.ListAsync(new ListComponentsFilter(OwnerIds: [owner.Id, otherOwner.Id]), Everything)).TotalCount);
        Assert.AreEqual(0, (await store.ListAsync(new ListComponentsFilter(OwnerIds: []), Everything)).TotalCount);
        Assert.AreEqual(2, (await store.ListAsync(new ListComponentsFilter(), Everything)).TotalCount);
    }

    [TestMethod]
    public async Task ComponentReadStore_List_FiltersByLifecycleAndSystem()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        var otherSystem = TestData.SoftwareSystem(owner.Id, actor.Id, "billing");
        _database.Context.SoftwareSystems.AddRange(system, otherSystem);
        await _database.Context.SaveChangesAsync();

        _database.Context.Components.Add(TestData.Component(
            owner.Id, actor.Id, system.Id, "a", lifecycle: LifecycleStage.Production));
        _database.Context.Components.Add(TestData.Component(
            owner.Id, actor.Id, system.Id, "b", lifecycle: LifecycleStage.Beta));
        _database.Context.Components.Add(TestData.Component(
            owner.Id, actor.Id, otherSystem.Id, "c", lifecycle: LifecycleStage.Beta));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ComponentReadStore(reading);

        Assert.AreEqual(2, (await store.ListAsync(new ListComponentsFilter(Lifecycle: "beta"), Everything)).TotalCount);
        Assert.AreEqual(2, (await store.ListAsync(new ListComponentsFilter(SoftwareSystemId: system.Id), Everything)).TotalCount);
        Assert.AreEqual(1, (await store.ListAsync(
            new ListComponentsFilter(Lifecycle: "beta", SoftwareSystemId: system.Id), Everything)).TotalCount);
    }

    // Why: an Api's spec versions are not a column of its row. A list of 25 APIs that loaded all their
    // history is the failure the old summary type existed to avoid, and the read model no longer carries
    // the collection at all — so this asserts the shape that replaced it rather than the projection.
    [TestMethod]
    public async Task ApiReadStore_List_DoesNotCarrySpecVersions()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var api = TestData.Api(owner.Id, actor.Id);
        api.PublishSpecVersion("1.0.0", "spec", "application/yaml", null, null, actor.Id);
        api.DraftSpecVersion("2.0.0-rc", "spec", "application/yaml", null, null, actor.Id);
        _database.Context.Apis.Add(api);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ApiReadStore(reading);
        var page = await store.ListAsync(new Application.Catalog.Apis.ListApisFilter(), Everything);

        // ApiModel has no spec-version member to populate — that is the guarantee, and it is enforced by
        // the compiler rather than by this assertion. What is worth checking here is that collapsing the
        // summary type away did not cost the list anything a caller relied on.
        Assert.AreEqual(1, page.TotalCount);
        var listed = page.Items.Single();
        Assert.AreEqual(api.Id, listed.Id);
        // The identity is the qualified name, not the bare segment — two teams may both own a
        // "checkout-v1", and only the namespace tells them apart.
        Assert.AreEqual("default/checkout-v1", listed.QualifiedName);
        Assert.IsNotNull(listed.Audit.CreatedBy);
    }

    // Why: this is the batch behind the schema's Api.specVersions field. One call must answer for every
    // Api on the page, and an Api with no versions must come back empty rather than missing — otherwise
    // a resolver cannot tell "none" from "not loaded" without a second round trip.
    [TestMethod]
    public async Task ApiReadStore_GetSpecVersionsForApis_BatchesAndKeepsResolvability()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var api = TestData.Api(owner.Id, actor.Id);
        api.PublishSpecVersion("1.0.0", "spec", "application/yaml", null, null, actor.Id);
        api.DraftSpecVersion("2.0.0", "spec", "application/yaml", null, null, actor.Id);
        var bare = TestData.Api(owner.Id, actor.Id, "no-spec");
        _database.Context.Apis.AddRange(api, bare);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ApiReadStore(reading);
        var lookup = await store.GetSpecVersionsForApisAsync([api.Id, bare.Id]);

        Assert.HasCount(2, lookup[api.Id]);
        Assert.IsEmpty(lookup[bare.Id]);
        var published = lookup[api.Id].Single(version => version.VersionTag == "1.0.0");
        var draft = lookup[api.Id].Single(version => version.VersionTag == "2.0.0");
        Assert.IsTrue(published.IsResolvable);
        Assert.IsTrue(published.IsPreferred);
        // A draft is not resolvable: nothing may pin to a version that has not been published.
        Assert.IsFalse(draft.IsResolvable);
        Assert.IsFalse(draft.IsPreferred);
    }

    // Why: "latest" is the version published last. Ranked by tag instead, "1.10" sorted before "1.9", and a patch to
    // an older line published today would never read as the latest.
    [TestMethod]
    public async Task ApiReadStore_MarksTheLatestPublishedVersion_ByWhenItWasPublished_NotByItsTag()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var api = TestData.Api(owner.Id, actor.Id);
        api.PublishSpecVersion("1.9", "spec", "application/yaml", null, null, actor.Id);
        api.PublishSpecVersion("1.10", "spec v2", "application/yaml", null, null, actor.Id);
        _database.Context.Apis.Add(api);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var versions = (await new ApiReadStore(reading).GetSpecVersionsForApisAsync([api.Id]))[api.Id].ToList();

        // Then
        Assert.AreEqual("1.10", versions.Single(version => version.IsLatestPublished).VersionTag);
    }
}
