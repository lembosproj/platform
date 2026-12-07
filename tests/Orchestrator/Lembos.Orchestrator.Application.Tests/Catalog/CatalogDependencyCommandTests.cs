using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Catalog;

/// <summary>
/// A component's and a resource's dependencies replaced, and each archived, through the handlers and the database:
/// each asks the specs what reads it before it changes anything.
/// </summary>
[TestClass]
public class CatalogDependencyCommandTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Guid ActorId, Component Component, Resource Cache, Resource Database)> SeedAsync()
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);

        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        context.SoftwareSystems.Add(system);
        await context.SaveChangesAsync();

        var component = TestData.Component(owner.Id, actor.Id, system.Id, "cart-service");
        var cache = TestData.Resource(owner.Id, actor.Id, system.Id, "session-cache");
        var database = TestData.Resource(owner.Id, actor.Id, system.Id, "orders-db");
        context.Components.Add(component);
        context.Resources.AddRange(cache, database);
        await context.SaveChangesAsync();

        return (actor.Id, component, cache, database);
    }

    private static CatalogDependencyDto DependsOn(Resource resource) =>
        new(nameof(CatalogDependencyType.DependsOn), CatalogEntityTypes.Resource, resource.Id);

    // Why: the handler names its subject to the specs it asks before the change, and that name must be the kebab-case
    // type every reference is stored under. Named any other way, the reference cannot be made, and adding the first
    // dependency to any component failed.
    [TestMethod]
    public async Task AComponentsDependencies_AreReplaced()
    {
        // Given
        var (actorId, component, cache, _) = await SeedAsync();

        // When
        await using (var writing = _database.NewContext())
        {
            await new ReplaceComponentDependenciesCommandHandler(
                    new ComponentRepository(writing), new InstanceSpecRepository(writing), new TestPrincipal(actorId),
                    new TestOwnershipGuard())
                .Handle(new ReplaceComponentDependenciesCommand(component.Id, [DependsOn(cache)]), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var stored = await reading.Components.SingleAsync(entity => entity.Id == component.Id);
        Assert.AreEqual(EntityRef(cache), stored.Dependencies.Single().Target);
    }

    [TestMethod]
    public async Task AResourcesDependencies_AreReplaced()
    {
        // Given
        var (actorId, _, cache, database) = await SeedAsync();

        // When
        await using (var writing = _database.NewContext())
        {
            await new ReplaceResourceDependenciesCommandHandler(
                    new ResourceRepository(writing), new InstanceSpecRepository(writing), new TestPrincipal(actorId),
                    new TestOwnershipGuard())
                .Handle(new ReplaceResourceDependenciesCommand(cache.Id, [DependsOn(database)]), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var stored = await reading.Resources.SingleAsync(entity => entity.Id == cache.Id);
        Assert.AreEqual(EntityRef(database), stored.Dependencies.Single().Target);
    }

    // Why: archiving asks the specs whether anything still reads the entry, under the same name as a dependency's
    // reference, so it failed for every component and resource in the same way.
    [TestMethod]
    public async Task AComponentAndAResource_AreArchived()
    {
        // Given
        var (actorId, component, cache, _) = await SeedAsync();

        // When
        await using (var writing = _database.NewContext())
        {
            await new ArchiveComponentCommandHandler(
                    new ComponentRepository(writing), new InstanceSpecRepository(writing), new TestPrincipal(actorId),
                    new TestOwnershipGuard())
                .Handle(new ArchiveComponentCommand(component.Id), CancellationToken.None);
            await new ArchiveResourceCommandHandler(
                    new ResourceRepository(writing), new InstanceSpecRepository(writing), new TestPrincipal(actorId),
                    new TestOwnershipGuard())
                .Handle(new ArchiveResourceCommand(cache.Id), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        Assert.IsTrue((await reading.Components.SingleAsync(entity => entity.Id == component.Id)).IsArchived);
        Assert.IsTrue((await reading.Resources.SingleAsync(entity => entity.Id == cache.Id)).IsArchived);
    }

    private static Domain.SeedWork.EntityRef EntityRef(Resource resource) =>
        Domain.SeedWork.EntityRef.To(CatalogEntityTypes.Resource, resource.Id);
}
