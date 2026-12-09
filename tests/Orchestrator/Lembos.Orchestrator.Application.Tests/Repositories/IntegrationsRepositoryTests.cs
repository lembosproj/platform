using GreenDonut.Data;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

[TestClass]
public class IntegrationsRepositoryTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static readonly Guid Production = Guid.CreateVersion7();
    private static readonly EntityRef Queue = EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7());

    private async Task<(Webhook Webhook, SigningKeyCredential Key)> SeedAsync(
        Guid? ownerId = null,
        IReadOnlyList<Guid>? environmentIds = null,
        IReadOnlyList<EntityRef>? subjectIds = null)
    {
        var owner = ownerId ?? TestData.SeedPrincipals(_database.Context).Owner.Id;
        var key = SigningKeyCredential.Generate(
            QualifiedName.In("webhooks", "signing-key-1"),
            new ProtectedSecret("first", "test", DateTimeOffset.UtcNow), owner, null, null);
        var webhook = new Webhook(
            owner, "deploy-bot", "https://hooks.example.test/a", key.Id,
            [WebhookEventTypes.CheckFailed, WebhookEventTypes.GroupFailed], includeSubgroups: false,
            environmentIds ?? [Production], subjectIds ?? [Queue], null);
        webhook.RecordVerificationFailure(webhook.Url, "It answered 404 Not Found.");

        _database.Context.Credentials.Add(key);
        _database.Context.Webhooks.Add(webhook);
        await _database.Context.SaveChangesAsync();
        return (webhook, key);
    }

    // Why: the event types are a converted column; a converter that wrote the wrong form would come back as a webhook
    // sent nothing, silently.
    [TestMethod]
    public async Task Webhook_RoundTripsWhatItIsSentAndWhyItWaits()
    {
        var (webhook, key) = await SeedAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Webhooks.SingleAsync(candidate => candidate.Id == webhook.Id);

        Assert.AreSequenceEqual([WebhookEventTypes.GroupFailed, WebhookEventTypes.CheckFailed], [.. stored.EventTypes]);
        Assert.AreEqual(WebhookConnection.Pending, stored.Connection);
        Assert.AreEqual("It answered 404 Not Found.", stored.ConnectionMessage);
        Assert.AreEqual(key.Id, stored.SigningKeyId);
        Assert.IsFalse(stored.IncludeSubgroups);
        Assert.AreSequenceEqual([Production], [.. stored.EnvironmentIds]);
        Assert.AreSequenceEqual([Queue], [.. stored.SubjectIds]);
    }

    // Why: a row names what its webhook is narrowed to; one gone must read as gone, not fail the tab or vanish unsaid.
    [TestMethod]
    public async Task TheReadStore_NamesWhatItIsNarrowedTo()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var (webhook, _) = await SeedAsync(
            scenario.OwnerId, [scenario.Environment.Id],
            [EntityRef.To(CatalogEntityTypes.Component, scenario.Component.Id), Queue]);

        await using var reading = _database.NewContext();
        var model = (await new WebhookReadStore(reading, TimeProvider.System).GetAsync(webhook.Id))!;

        Assert.AreEqual(scenario.Environment.Name.ToString(), model.Environments.Single().Name);
        Assert.AreEqual(DeliveryEntityTypes.Environment, model.Environments.Single().Type);
        Assert.AreSequenceEqual(
            [scenario.Component.Name.ToString(), null],
            [.. model.Subjects.Select(subject => subject.Name)]);
    }

    // Why: the index is what makes publishing an event again owe nothing twice when two publishes race.
    [TestMethod]
    public async Task OneEventOwedTwiceToOneWebhook_IsRefusedByTheStore()
    {
        var (webhook, _) = await SeedAsync();

        _database.Context.WebhookDeliveries.Add(new WebhookDelivery(
            webhook.Id, "event-1", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        _database.Context.WebhookDeliveries.Add(new WebhookDelivery(
            webhook.Id, "event-1", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), DateTimeOffset.UtcNow));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    [TestMethod]
    public async Task TheReadStore_SaysWhileThePreviousKeyStillSigns()
    {
        var (webhook, key) = await SeedAsync();
        // Whole seconds: SQLite keeps a timestamp to the millisecond.
        var rotatedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        key.Rotate(new ProtectedSecret("second", "test", rotatedAt), rotatedAt, null);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var model = (await new WebhookReadStore(reading, TimeProvider.System).ListForGroupAsync(webhook.OwnerId)).Single();

        Assert.AreEqual(rotatedAt + SigningKeyCredential.Overlap, model.PreviousKeyRetiresAt);
        Assert.AreEqual(rotatedAt, model.SigningKeyRotatedAt);
        Assert.AreEqual(nameof(WebhookConnection.Pending), model.Connection);
    }

    [TestMethod]
    public async Task TheReadStore_ListsALogNewestFirst_WithinItsAge()
    {
        var (webhook, _) = await SeedAsync();
        var now = DateTimeOffset.UtcNow;
        _database.Context.WebhookDeliveries.AddRange(
            new WebhookDelivery(webhook.Id, "old", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), now.AddDays(-40)),
            new WebhookDelivery(webhook.Id, "earlier", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), now.AddHours(-2)),
            new WebhookDelivery(webhook.Id, "later", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), now.AddHours(-1)));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new WebhookReadStore(reading, TimeProvider.System);
        var page = await store.ListDeliveriesAsync(webhook.Id, now - WebhookDelivery.KeptFor, new PagingArguments(10));
        var due = await store.ListDeliveriesOwedBeforeAsync(now - WebhookDelivery.KeptFor, 10);

        Assert.AreSequenceEqual(["later", "earlier"], [.. page.Items.Select(item => item.EventId)]);
        Assert.AreEqual(2, page.TotalCount);
        Assert.HasCount(1, due);
    }
}
