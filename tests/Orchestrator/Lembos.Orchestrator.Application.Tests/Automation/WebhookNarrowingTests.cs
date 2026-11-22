using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation;

/// <summary>
/// What a webhook may be narrowed to — what its group owns, and what its subgroups own while it covers them — and which
/// webhooks an environment's, a component's or a resource's page lists (ADR020).
/// </summary>
[TestClass]
public class WebhookNarrowingTests
{
    private OrchestratorDatabase _database = null!;
    private DeliveryScenario _scenario = null!;

    /// <summary>The group above the scenario's owner, whose webhooks hear of what the owner owns while they cover it.</summary>
    private Group _above = null!;

    /// <summary>A group beside both, which owns nothing the scenario does.</summary>
    private Group _beside = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _database = new OrchestratorDatabase();
        _scenario = await DeliveryScenario.SeedAsync(_database);

        _above = new Group("organisation");
        _beside = new Group("elsewhere");
        _database.Context.Groups.AddRange(_above, _beside);
        await _database.Context.SaveChangesAsync();
        _scenario.Owner.ChangeParent(_above.Id, [_above.Id], null);
        await _database.Context.SaveChangesAsync();
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    internal static WebhookNarrowingCheck Check(OrchestratorDbContext context, IOwnershipGuard guard) =>
        new(new EnvironmentRepository(context), new ComponentRepository(context), new ResourceRepository(context),
            new GroupRepository(context), guard);

    private WebhookSubjectDto Component => new(CatalogEntityTypes.Component, _scenario.Component.Id);

    private WebhookSubjectDto Resource => new(CatalogEntityTypes.Resource, _scenario.Resource.Id);

    private async Task<Guid> AddAsync(
        Guid groupId,
        bool includeSubgroups = true,
        IReadOnlyList<Guid>? environmentIds = null,
        IReadOnlyList<WebhookSubjectDto>? subjectIds = null,
        IOwnershipGuard? guard = null,
        string url = "https://hooks.example.test/a",
        params string[] eventTypes)
    {
        guard ??= new TestOwnershipGuard();
        await using var context = _database.NewContext();
        var added = await new AddGroupWebhookCommandHandler(
                new WebhookRepository(context), new GroupRepository(context), new CredentialRepository(context),
                new PassThroughProtector(), Check(context, guard), guard, new TestPrincipal(_scenario.ActorId))
            .Handle(
                new AddGroupWebhookCommand(
                    groupId, "deploy-bot", url, eventTypes.Length > 0 ? eventTypes : [WebhookEventTypes.GroupFailed],
                    includeSubgroups, environmentIds, subjectIds),
                CancellationToken.None);
        await context.SaveChangesAsync();
        return added.WebhookId;
    }

    private async Task<Webhook> WebhookAsync(Guid id)
    {
        await using var reading = _database.NewContext();
        return await reading.Webhooks.AsNoTracking().SingleAsync(webhook => webhook.Id == id);
    }

    private sealed class PassThroughProtector : ICredentialProtector
    {
        public ProtectedSecret Protect(CredentialMaterial material) =>
            new($"protected:{material.Token}", ICredentialProtector.Purpose, DateTimeOffset.UtcNow);

        public CredentialMaterial Unprotect(ProtectedSecret secret) => new(Token: secret.Ciphertext["protected:".Length..]);
    }

    /// <summary>Reaches only the groups given, as a member of those alone would.</summary>
    private sealed class ReachesOnly(params Guid[] groups) : IOwnershipGuard
    {
        public ValueTask EnsureReachesAsync(Guid ownerGroupId, string entityDescription, CancellationToken cancellationToken = default) =>
            groups.Contains(ownerGroupId)
                ? ValueTask.CompletedTask
                : throw new ForbiddenException($"Test guard refuses reach to {entityDescription}.");

        public ValueTask EnsureReachesAsync(
            Guid ownerGroupId,
            EntityRef entity,
            Func<string, string>? describe = null,
            CancellationToken cancellationToken = default) =>
            EnsureReachesAsync(ownerGroupId, entity.ToString(), cancellationToken);

        public ValueTask<bool> ReachesAsync(Guid ownerGroupId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(groups.Contains(ownerGroupId));
    }

    // ── Picking ──

    [TestMethod]
    public async Task Add_NarrowedToWhatItsGroupOwns_KeepsTheNarrowing()
    {
        // When
        var id = await AddAsync(_scenario.OwnerId, environmentIds: [_scenario.Environment.Id], subjectIds: [Component, Resource]);

        // Then
        var webhook = await WebhookAsync(id);
        Assert.AreSequenceEqual([_scenario.Environment.Id], [.. webhook.EnvironmentIds]);
        Assert.AreSequenceEqual(
            [EntityRef.To(CatalogEntityTypes.Component, _scenario.Component.Id), EntityRef.To(CatalogEntityTypes.Resource, _scenario.Resource.Id)],
            [.. webhook.SubjectIds]);
    }

    // Why: a webhook narrowed onto another team's component would never hear of it — its group does not — while its row
    // said it did.
    [TestMethod]
    public async Task Add_NarrowedToAnotherGroupsComponent_IsRefused_NamingIt()
    {
        // When
        var adding = () => AddAsync(_beside.Id, subjectIds: [Component]);

        // Then
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(adding);
        Assert.Contains(_scenario.Component.Name.ToString(), refusal.Message);
    }

    // Why: what a subgroup owns reaches a webhook only while it covers subgroups, so only then may it be picked.
    [TestMethod]
    public async Task Add_NarrowedToASubgroupsEnvironment_OnlyWhileItCoversSubgroups()
    {
        // When
        var covering = await AddAsync(_above.Id, includeSubgroups: true, environmentIds: [_scenario.Environment.Id]);
        var ownOnly = () => AddAsync(
            _above.Id, includeSubgroups: false, environmentIds: [_scenario.Environment.Id], url: "https://hooks.example.test/b");

        // Then
        Assert.AreSequenceEqual([_scenario.Environment.Id], [.. (await WebhookAsync(covering)).EnvironmentIds]);
        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(ownOnly);
        Assert.Contains(_scenario.Environment.Name.ToString(), refusal.Message);
    }

    [TestMethod]
    public async Task Add_NarrowedToNothingThatExists_IsRefused()
    {
        // When
        var adding = () => AddAsync(_scenario.OwnerId, environmentIds: [Guid.CreateVersion7()]);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(adding);
    }

    // Why: reach is the second layer (ADR006); each pick is asked of the guard as well as of the webhook's group.
    [TestMethod]
    public async Task Add_AsksReachToWhatItPicks()
    {
        // Given
        var guard = new TestOwnershipGuard();

        // When
        await AddAsync(_above.Id, subjectIds: [Component], guard: guard);

        // Then
        Assert.AreSequenceEqual([_above.Id, _scenario.OwnerId], [.. guard.Consulted]);
    }

    // Why: every pick is asked again on a change; one turning subgroups off cannot keep a subgroup's component it no
    // longer hears of.
    [TestMethod]
    public async Task Update_NoLongerCoveringSubgroups_RefusesASubgroupsPick()
    {
        // Given
        var id = await AddAsync(_above.Id, includeSubgroups: true, subjectIds: [Component]);

        // When
        await using var context = _database.NewContext();
        var guard = new TestOwnershipGuard();
        var changing = async () => await new UpdateGroupWebhookCommandHandler(
                new WebhookRepository(context), new GroupRepository(context), Check(context, guard), guard,
                new TestPrincipal(_scenario.ActorId))
            .Handle(
                new UpdateGroupWebhookCommand(
                    id, "deploy-bot", "https://hooks.example.test/a", [WebhookEventTypes.GroupFailed], false, [], [Component]),
                CancellationToken.None);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(changing);
    }

    // ── What a page lists ──

    private async Task<IReadOnlyList<EntityWebhookModel>> ListAsync(string entityType, Guid entityId, IOwnershipGuard? guard = null)
    {
        await using var context = _database.NewContext();
        return await new ListWebhooksForEntityQueryHandler(
                new WebhookRepository(context), new GroupRepository(context), new EnvironmentRepository(context),
                new ComponentRepository(context), new ResourceRepository(context), guard ?? new TestOwnershipGuard())
            .Handle(new ListWebhooksForEntityQuery(entityType, entityId), CancellationToken.None);
    }

    // Why: the page says who is told of the component; a webhook narrowed to something else, or one of a group above that
    // does not cover subgroups, is not told and must not be listed.
    [TestMethod]
    public async Task AComponentsPage_ListsTheWebhooksItsEventsReach()
    {
        // Given
        var own = await AddAsync(_scenario.OwnerId, url: "https://hooks.example.test/own");
        await AddAsync(_scenario.OwnerId, subjectIds: [Resource], url: "https://hooks.example.test/resource");
        var above = await AddAsync(_above.Id, environmentIds: [_scenario.Environment.Id], url: "https://hooks.example.test/above");
        await AddAsync(_above.Id, includeSubgroups: false, url: "https://hooks.example.test/above-own");
        await AddAsync(_scenario.OwnerId, url: "https://hooks.example.test/checks", eventTypes: WebhookEventTypes.CheckFailed);

        // When
        var listed = await ListAsync("component", _scenario.Component.Id);

        // Then
        Assert.AreSequenceEqual([own, above], [.. listed.Select(webhook => webhook.Id)]);
        Assert.AreEqual(_above.Name, listed[1].GroupName);
        Assert.AreSequenceEqual([WebhookEventTypes.GroupFailed], [.. listed[0].EventTypes]);
    }

    // Why: an environment's own events name no component or resource, so a webhook narrowed to one does not hear them.
    [TestMethod]
    public async Task AnEnvironmentsPage_LeavesOutAWebhookNarrowedToSubjects()
    {
        // Given
        var own = await AddAsync(_scenario.OwnerId, environmentIds: [_scenario.Environment.Id], url: "https://hooks.example.test/own");
        await AddAsync(_scenario.OwnerId, subjectIds: [Component], url: "https://hooks.example.test/component");

        // When
        var listed = await ListAsync("environment", _scenario.Environment.Id);

        // Then
        Assert.AreSequenceEqual([own], [.. listed.Select(webhook => webhook.Id)]);
    }

    // Why: a webhook's URL and log are its group's; a reader who does not reach the group above is not shown its webhook.
    [TestMethod]
    public async Task APage_ListsOnlyWhatTheReaderReaches()
    {
        // Given
        var own = await AddAsync(_scenario.OwnerId, url: "https://hooks.example.test/own");
        await AddAsync(_above.Id, url: "https://hooks.example.test/above");

        // When
        var listed = await ListAsync("resource", _scenario.Resource.Id, new ReachesOnly(_scenario.OwnerId));

        // Then
        Assert.AreSequenceEqual([own], [.. listed.Select(webhook => webhook.Id)]);
    }

    [TestMethod]
    public async Task APage_OfSomethingAWebhookIsNotNarrowedTo_IsRefused() =>
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => ListAsync("api", Guid.CreateVersion7()));
}
