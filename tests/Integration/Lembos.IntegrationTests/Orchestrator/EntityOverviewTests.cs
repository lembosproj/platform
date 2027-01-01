using System.Text.Json;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>That one query answers what an entity is, where it runs and what was done to it, on a started platform.</summary>
/// <remarks>
/// The sample places nothing, so each test places a sample entity in a sample environment and removes the placement.
/// </remarks>
[TestClass]
public class EntityOverviewTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string Fields = """
        type name lifecycle status owner { name }
        placements {
          instanceId status health isOutOfDate hasDrifted deployedAt slotName specVersionTag
          environment { qualifiedName } artifact { id } addresses { name url }
        }
        recentWork { id }
        """;

    // Why: the handler tests run on SQLite, and a filter Npgsql cannot translate fails only when it runs. The fields a
    // resolver loads are checked nowhere else.
    [TestMethod]
    public async Task AComponentsOverview_IsAnsweredInOneQuery()
    {
        await using var context = NewContext();
        var component = await context.Components.AsNoTracking().FirstAsync(TestContext.CancellationToken);

        await AssertOverviewAsync(
            context, InstanceType.Component, EntityRef.To(CatalogEntityTypes.Component, component.Id), component.OwnerId,
            "componentOverview");
    }

    [TestMethod]
    public async Task AResourcesOverview_IsAnsweredInOneQuery()
    {
        await using var context = NewContext();
        var resource = await context.Resources.AsNoTracking().FirstAsync(TestContext.CancellationToken);

        await AssertOverviewAsync(
            context, InstanceType.Resource, EntityRef.To(CatalogEntityTypes.Resource, resource.Id), resource.OwnerId,
            "resourceOverview");
    }

    private async Task AssertOverviewAsync(
        OrchestratorDbContext context, InstanceType type, EntityRef subject, Guid ownerId, string field)
    {
        var environment = await context.Environments.AsNoTracking().FirstAsync(TestContext.CancellationToken);
        var placement = WorkloadInstance.For(
            type, subject, EntityRef.To(DeliveryEntityTypes.Environment, environment.Id), Guid.CreateVersion7(), "overview",
            new DesiredState(
                EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null, null, null, null),
            ownerId, GlobalAdminUser.Id);
        context.Add(placement);
        await context.SaveChangesAsync(TestContext.CancellationToken);

        try
        {
            var response = await PlatformCalls.GraphQlAsync(
                await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken),
                $"query Overview($id: UUID!) {{ {field}(id: $id) {{ {Fields} }} }}", new { id = subject.Id },
                TestContext.CancellationToken);

            Assert.IsEmpty(PlatformCalls.ErrorCodesOf(response), response.ToString());
            var overview = response.GetProperty("data").GetProperty(field);
            Assert.AreEqual(subject.Type, overview.GetProperty("type").GetString());
            Assert.AreNotEqual(JsonValueKind.Null, overview.GetProperty("owner").ValueKind);

            var placed = overview.GetProperty("placements").EnumerateArray()
                .Single(each => each.GetProperty("instanceId").GetGuid() == placement.Id);
            Assert.AreEqual("NOT_BUILT", placed.GetProperty("status").GetString());
            Assert.AreEqual("overview", placed.GetProperty("slotName").GetString());
            Assert.AreNotEqual(JsonValueKind.Null, placed.GetProperty("environment").ValueKind);
        }
        finally
        {
            await context.Instances.Where(instance => instance.Id == placement.Id)
                .ExecuteDeleteAsync(TestContext.CancellationToken);
        }
    }

    private static OrchestratorDbContext NewContext() =>
        new(new DbContextOptionsBuilder<OrchestratorDbContext>().UseNpgsql(LembosApp.OrchestratorConnectionString).Options);
}
