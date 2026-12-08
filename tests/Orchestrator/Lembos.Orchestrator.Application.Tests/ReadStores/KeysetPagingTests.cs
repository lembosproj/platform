using System.Security.Cryptography;
using GreenDonut.Data;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.PlacementRules;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;
using Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;
using Lembos.Orchestrator.Infrastructure.ReadStores.Governance;
using Lembos.Orchestrator.Infrastructure.ReadStores.Infrastructure;
using Lembos.Orchestrator.Infrastructure.ReadStores.Organization;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.ReadStores;

/// <summary>
/// Each list's connection reads a keyset page on SQLite: a row added before the cursor neither repeats a row nor skips
/// one, which an offset page does (ADR009).
/// </summary>
[TestClass]
public class KeysetPagingTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private OrchestratorDbContext Context => _database.Context;

    /// <summary>
    /// Reads the first page, adds a row that sorts first, and reads the next page from the first page's cursor. The
    /// pages are compared with the order the list had before the row was added.
    /// </summary>
    /// <param name="read">One page of the list, read through its store over a context of its own.</param>
    /// <param name="addFirst">Adds a row that sorts before every row already there; returns its id.</param>
    /// <param name="idOf">A row's id, to compare pages by.</param>
    /// <param name="size">How many rows a page holds. At least two pages' worth of rows are seeded.</param>
    private static async Task AssertAddingBeforeTheCursorSkipsNothingAsync<T>(
        Func<OrchestratorDbContext, PagingArguments, Task<Page<T>>> read,
        Func<Task<Guid>> addFirst,
        Func<T, Guid> idOf,
        OrchestratorDatabase database,
        int size = 2)
    {
        // Given: the order before anything is added
        var before = await ReadAsync(read, database, new PagingArguments(KeysetPagesMax) { IncludeTotalCount = true });
        Assert.IsTrue(before.Count >= size * 2, "Seed at least two pages of rows.");

        // When: the first page, then a row that sorts before it, then the next page from the first page's cursor
        var first = await ReadAsync(read, database, new PagingArguments(size) { IncludeTotalCount = true });
        await Task.Delay(20);
        var added = await addFirst();
        var second = await ReadAsync(read, database, new PagingArguments(size, after: first.CreateCursor(first.Entries[^1])));
        var after = await ReadAsync(read, database, new PagingArguments(KeysetPagesMax));

        // Then
        Assert.AreEqual(added, idOf(after[0]), "The added row is to sort first, before the cursor.");
        Assert.AreSequenceEqual([.. before.Take(size).Select(idOf)], [.. first.Select(idOf)]);
        Assert.AreEqual(before.Count, first.TotalCount);
        Assert.IsTrue(first.HasNextPage);
        Assert.AreSequenceEqual([.. before.Skip(size).Take(size).Select(idOf)], [.. second.Select(idOf)]);
    }

    private const int KeysetPagesMax = Common.KeysetPages.MaxPageSize;

    private static async Task<Page<T>> ReadAsync<T>(
        Func<OrchestratorDbContext, PagingArguments, Task<Page<T>>> read,
        OrchestratorDatabase database,
        PagingArguments paging)
    {
        await using var reading = database.NewContext();
        return await read(reading, paging);
    }

    private Task AssertAsync<T>(
        Func<OrchestratorDbContext, PagingArguments, Task<Page<T>>> read,
        Func<Task<Guid>> addFirst,
        Func<T, Guid> idOf,
        int size = 2) =>
        AssertAddingBeforeTheCursorSkipsNothingAsync(read, addFirst, idOf, _database, size);

    private async Task<Guid> SaveAsync<TEntity>(TEntity entity, Func<TEntity, Guid> idOf) where TEntity : class
    {
        Context.Add(entity);
        await Context.SaveChangesAsync();
        return idOf(entity);
    }

    private static readonly string[] Names = ["b", "d", "f", "h", "j"];

    // ── Catalog ──

    [TestMethod]
    public async Task Apis_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.Apis.Add(TestData.Api(owner.Id, actor.Id, $"{name}-api"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new ApiReadStore(reading).ListPageAsync(new ListApisQuery(), paging),
            () => SaveAsync(TestData.Api(owner.Id, actor.Id, "a-api"), api => api.Id),
            api => api.Id);
    }

    [TestMethod]
    public async Task BusinessDomains_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.BusinessDomains.Add(TestData.BusinessDomain(owner.Id, actor.Id, $"{name}-domain"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new BusinessDomainReadStore(reading).ListPageAsync(new ListBusinessDomainsQuery(), paging),
            () => SaveAsync(TestData.BusinessDomain(owner.Id, actor.Id, "a-domain"), domain => domain.Id),
            domain => domain.Id);
    }

    [TestMethod]
    public async Task SoftwareSystems_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.SoftwareSystems.Add(TestData.SoftwareSystem(owner.Id, actor.Id, $"{name}-system"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new SoftwareSystemReadStore(reading).ListPageAsync(new ListSoftwareSystemsQuery(), paging),
            () => SaveAsync(TestData.SoftwareSystem(owner.Id, actor.Id, "a-system"), system => system.Id),
            system => system.Id);
    }

    [TestMethod]
    public async Task Components_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        var system = await SystemAsync(owner.Id, actor.Id);
        foreach (var name in Names)
            Context.Components.Add(TestData.Component(owner.Id, actor.Id, system, $"{name}-component"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new ComponentReadStore(reading).ListPageAsync(new ListComponentsQuery(), paging),
            () => SaveAsync(TestData.Component(owner.Id, actor.Id, system, "a-component"), component => component.Id),
            component => component.Id);
    }

    [TestMethod]
    public async Task Resources_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        var system = await SystemAsync(owner.Id, actor.Id);
        foreach (var name in Names)
            Context.Resources.Add(TestData.Resource(owner.Id, actor.Id, system, $"{name}-resource"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new ResourceReadStore(reading).ListPageAsync(new ListResourcesQuery(), paging),
            () => SaveAsync(TestData.Resource(owner.Id, actor.Id, system, "a-resource"), resource => resource.Id),
            resource => resource.Id);
    }

    private async Task<Guid> SystemAsync(Guid ownerId, Guid actorId) =>
        await SaveAsync(TestData.SoftwareSystem(ownerId, actorId), system => system.Id);

    // ── Infrastructure ──

    [TestMethod]
    public async Task Blueprints_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.Blueprints.Add(TestData.Blueprint(owner.Id, actor.Id, $"{name}-blueprint"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new BlueprintReadStore(reading).ListPageAsync(new ListBlueprintsQuery(), paging),
            () => SaveAsync(TestData.Blueprint(owner.Id, actor.Id, "a-blueprint"), blueprint => blueprint.Id),
            blueprint => blueprint.Id);
    }

    [TestMethod]
    public async Task Artifacts_ANewerRowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        var component = Guid.CreateVersion7();
        foreach (var (name, index) in Names.Select((name, index) => (name, index)))
        {
            Context.Artifacts.Add(TestData.Artifact(owner.Id, actor.Id, component, Digest(index), tag: name));
            await Context.SaveChangesAsync();
            await Task.Delay(5);
        }

        await AssertAsync(
            (reading, paging) => new ArtifactReadStore(reading).ListPageAsync(new ListArtifactsQuery(), paging),
            () => SaveAsync(TestData.Artifact(owner.Id, actor.Id, component, Digest(9), tag: "newest"), artifact => artifact.Id),
            artifact => artifact.Id);

        static string Digest(int index) => "sha256:" + new string((char)('0' + index), 64);
    }

    [TestMethod]
    public async Task ExecutionTargets_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.ExecutionTargets.Add(TestData.ExecutionTarget(owner.Id, actor.Id, $"{name}-target"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new ExecutionTargetReadStore(reading).ListPageAsync(new ListExecutionTargetsQuery(), paging),
            () => SaveAsync(TestData.ExecutionTarget(owner.Id, actor.Id, "a-target"), target => target.Id),
            target => target.Id);
    }

    [TestMethod]
    public async Task Credentials_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.Credentials.Add(TestData.TargetCredential(owner.Id, actor.Id, name: $"{name}-keys"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new CredentialReadStore(reading).ListPageAsync(new ListCredentialsQuery(), null, paging),
            () => SaveAsync(TestData.TargetCredential(owner.Id, actor.Id, name: "a-keys"), credential => credential.Id),
            credential => credential.Id);
    }

    // ── Delivery ──

    [TestMethod]
    public async Task Environments_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.Environments.Add(Environment(owner.Id, actor.Id, $"{name}-env"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new EnvironmentReadStore(reading).ListPageAsync(new ListEnvironmentsQuery(), paging),
            () => SaveAsync(Environment(owner.Id, actor.Id, "a-env"), environment => environment.Id),
            environment => environment.Id);

        static DeliveryEnvironment Environment(Guid ownerId, Guid actorId, string name) =>
            new(QualifiedName.Default(name), EnvironmentType.Dedicated, EnvironmentStage.Production, ownerId, null, actorId);
    }

    [TestMethod]
    public async Task PlacementRules_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.PlacementRules.Add(TestData.PlacementRule(owner.Id, actor.Id, $"{name}-rule"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new PlacementRuleReadStore(reading).ListPageAsync(new ListPlacementRulesQuery(), paging),
            () => SaveAsync(TestData.PlacementRule(owner.Id, actor.Id, "a-rule"), rule => rule.Id),
            rule => rule.Id);
    }

    // Why: the instance list orders by references, which have no cursor form, so its keys are paged in memory. A cursor
    // there must still hold when an instance is added before it.
    [TestMethod]
    public async Task WorkloadInstances_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        // Five component instances with the scenario's own. The one added names a component whose id begins with zeros,
        // so its reference sorts before the others.
        for (var count = 0; count < 4; count++)
            Context.WorkloadInstances.Add(Placement(scenario));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new WorkloadInstanceReadStore(reading).ListPageAsync(
                new ListWorkloadInstancesQuery(), paging),
            () => SaveAsync(
                Placement(scenario, new Guid("00000000-0000-0000-0000-000000000001")), instance => instance.Id),
            instance => instance.Id);

        static WorkloadInstance Placement(DeliveryScenario scenario, Guid? subject = null) =>
            WorkloadInstance.For(
                InstanceType.Component,
                EntityRef.To(CatalogEntityTypes.Component, subject ?? Guid.CreateVersion7()),
                scenario.Environment.ToRef(),
                scenario.SlotInstance.Id,
                scenario.SlotName,
                new DesiredState(
                    EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id),
                    scenario.Artifact.ToRef(), null, null, null),
                scenario.OwnerId,
                scenario.ActorId);
    }

    // ── Governance ──

    [TestMethod]
    public async Task Policies_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.Policies.Add(TestData.Policy(owner.Id, actor.Id, $"{name}-policy"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new PolicyReadStore(reading).ListPageAsync(new ListPoliciesQuery(), paging),
            () => SaveAsync(TestData.Policy(owner.Id, actor.Id, "a-policy"), policy => policy.Id),
            policy => policy.Id);
    }

    [TestMethod]
    public async Task AuditLog_ANewerEntryAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var entity = Guid.CreateVersion7();
        foreach (var name in Names)
        {
            Context.AuditLog.Add(Entry(entity, name));
            await Context.SaveChangesAsync();
            await Task.Delay(5);
        }

        await AssertAsync(
            (reading, paging) => new AuditLogReadStore(reading).ListPageAsync(new ListAuditLogQuery(EntityId: entity), paging),
            () => SaveAsync(Entry(entity, "newest"), entry => entry.Id),
            entry => entry.Id);

        static AuditLog Entry(Guid entity, string name) =>
            new(entity, "component", "component-renamed", null, null, description: $"Renamed to {name}");
    }

    // ── Organization ──

    [TestMethod]
    public async Task Roles_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        foreach (var name in Names)
            Context.Roles.Add(TestData.Role($"{name}-role"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new RoleReadStore(reading).ListPageAsync(new ListRolesQuery(), paging),
            () => SaveAsync(TestData.Role("a-role"), role => role.Id),
            role => role.Id);
    }

    [TestMethod]
    public async Task Groups_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        foreach (var name in Names)
            Context.Groups.Add(new Group($"{name}-group"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new GroupReadStore(reading).ListPageAsync(new ListGroupsQuery(), paging),
            () => SaveAsync(new Group("a-group"), group => group.Id),
            group => group.Id);
    }

    [TestMethod]
    public async Task Users_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        foreach (var name in Names)
            Context.Users.Add(new User($"{name}-user", $"{name}@example.test"));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new UserReadStore(reading).ListPageAsync(new ListUsersQuery(), paging),
            () => SaveAsync(new User("a-user", "a@example.test"), user => user.Id),
            user => user.Id);
    }

    [TestMethod]
    public async Task ServiceAccounts_ARowAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.Principals.Add(Account($"{name}-bot", owner.Id, actor.Id));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new ServiceAccountReadStore(reading).ListPageAsync(new ListServiceAccountsQuery(), paging),
            () => SaveAsync(Account("a-bot", owner.Id, actor.Id), account => account.Id),
            account => account.Id);

        static ServiceAccount Account(string name, Guid ownerId, Guid actorId)
        {
            using var rsa = RSA.Create(2048);
            return ServiceAccount.CreateOwned(
                name, $"{name}-client", ownerId,
                ServiceAccountKey.Parse(rsa.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow), actorId);
        }
    }

    [TestMethod]
    public async Task Notifications_ANewerOneAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (actor, _) = TestData.SeedPrincipals(Context);
        var raised = DateTimeOffset.UtcNow.AddHours(-1);
        foreach (var (name, index) in Names.Select((name, index) => (name, index)))
            Context.Notifications.Add(Raise(actor.Id, name, raised.AddMinutes(index)));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new NotificationReadStore(reading).ListPageAsync(actor.Id, null, null, null, paging),
            () => SaveAsync(Raise(actor.Id, "newest", DateTimeOffset.UtcNow), notification => notification.Id),
            notification => notification.Id);

        static Notification Raise(Guid recipient, string name, DateTimeOffset at) =>
            Notification.Raise(
                recipient, NotificationTopic.InstanceWorkFailed, name, $"{name} failed", "It failed.",
                new NotificationPage("component", Guid.CreateVersion7()), Guid.CreateVersion7(), at);
    }

    // ── Automation ──

    [TestMethod]
    public async Task WebhookDeliveries_ANewerOneAddedBeforeTheCursor_SkipsNothingAndRepeatsNothing()
    {
        var (_, owner) = TestData.SeedPrincipals(Context);
        var key = SigningKeyCredential.Generate(
            QualifiedName.In("webhooks", "signing-key-1"),
            new ProtectedSecret("first", "test", DateTimeOffset.UtcNow), owner.Id, null, null);
        var webhook = new Webhook(
            owner.Id, "deploy-bot", "https://hooks.example.test/a", key.Id, [WebhookEventTypes.GroupFailed],
            includeSubgroups: false, null, null, null);
        Context.Credentials.Add(key);
        Context.Webhooks.Add(webhook);

        var at = DateTimeOffset.UtcNow.AddHours(-1);
        foreach (var (name, index) in Names.Select((name, index) => (name, index)))
            Context.WebhookDeliveries.Add(Delivery(webhook.Id, name, at.AddMinutes(index)));
        await Context.SaveChangesAsync();

        await AssertAsync(
            (reading, paging) => new WebhookReadStore(reading, TimeProvider.System).ListDeliveriesPageAsync(webhook.Id, at.AddDays(-1), paging),
            () => SaveAsync(Delivery(webhook.Id, "newest", DateTimeOffset.UtcNow), delivery => delivery.Id),
            delivery => delivery.Id);

        static WebhookDelivery Delivery(Guid webhookId, string name, DateTimeOffset at) =>
            new(webhookId, $"event-{name}", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), at);
    }

    // ── Pages of nearby rows ──

    // Why: a pager offers the pages near the one in view, by number. A cursor for page 3, made on page 1, must read
    // page 3's rows rather than the next page's, and the page must have its number whether or not the caller asked for
    // relative cursors.
    [TestMethod]
    public async Task ARelativeCursor_ReadsThePageItNumbers()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.Apis.Add(TestData.Api(owner.Id, actor.Id, $"{name}-api"));
        await Context.SaveChangesAsync();

        // When
        var first = await ReadApisAsync(new PagingArguments(2));
        var third = await ReadApisAsync(new PagingArguments(2, after: first.CreateCursor(first.Entries[^1], 1)));

        // Then
        Assert.AreEqual(1, first.Index);
        Assert.AreEqual(3, third.Index);
        Assert.AreSequenceEqual(["default/j-api"], [.. third.Select(api => api.QualifiedName)]);
        Assert.IsFalse(third.HasNextPage);
    }

    // Why: a cursor from another list is the caller's mistake, such as a link from one page pasted into another. It must
    // say so, rather than answer as if the server had failed.
    [TestMethod]
    public async Task ACursorFromAnotherList_IsRefusedAsTheCallers()
    {
        // Given: an Api's cursor, which holds a namespace, a name and an id; a role's holds a name and an id
        var (actor, owner) = TestData.SeedPrincipals(Context);
        foreach (var name in Names)
            Context.Apis.Add(TestData.Api(owner.Id, actor.Id, $"{name}-api"));
        await Context.SaveChangesAsync();

        var apis = await ReadApisAsync(new PagingArguments(2));
        await using var reading = _database.NewContext();

        // When / Then
        await Assert.ThrowsExactlyAsync<Exceptions.ValidationException>(
            () => new RoleReadStore(reading).ListPageAsync(
                new ListRolesQuery(), new PagingArguments(2, after: apis.CreateCursor(apis.Entries[^1]))));
    }

    private async Task<Page<ApiModel>> ReadApisAsync(PagingArguments paging)
    {
        await using var reading = _database.NewContext();
        return await new ApiReadStore(reading).ListPageAsync(new ListApisQuery(), paging);
    }
}
