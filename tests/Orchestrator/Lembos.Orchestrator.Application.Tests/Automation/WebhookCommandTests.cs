using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using Lembos.Orchestrator.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation;

/// <summary>
/// A group's webhooks as people change them and the Notifier reports on them: a key of their own shown once, reach
/// asked, what an endpoint answered recorded once, and a log kept 30 days (ADR020).
/// </summary>
[TestClass]
public class WebhookCommandTests
{
    private OrchestratorDatabase _database = null!;
    private Guid _actorId;
    private Guid _groupId;

    /// <summary>Reversible and visibly fake, so a test can tell which key came back.</summary>
    private sealed class PlainProtector : ICredentialProtector
    {
        public ProtectedSecret Protect(CredentialMaterial material) =>
            new($"protected:{material.Token}", ICredentialProtector.Purpose, DateTimeOffset.UtcNow);

        public CredentialMaterial Unprotect(ProtectedSecret secret) =>
            new(Token: secret.Ciphertext["protected:".Length..]);
    }

    private static readonly PlainProtector Protector = new();

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _actorId = actor.Id;
        _groupId = owner.Id;
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Guid WebhookId, string Key)> AddAsync(string url = "https://hooks.example.test/a", TestOwnershipGuard? guard = null)
    {
        await using var context = _database.NewContext();
        guard ??= new TestOwnershipGuard();
        var added = await new AddGroupWebhookCommandHandler(
                new WebhookRepository(context), new GroupRepository(context), new CredentialRepository(context), Protector,
                WebhookNarrowingTests.Check(context, guard), guard, new TestPrincipal(_actorId))
            .Handle(new AddGroupWebhookCommand(_groupId, "deploy-bot", url, [WebhookEventTypes.GroupFailed]), CancellationToken.None);
        await context.SaveChangesAsync();
        return (added.WebhookId, added.SigningKey);
    }

    private async Task<Webhook> WebhookAsync(Guid id)
    {
        await using var reading = _database.NewContext();
        return await reading.Webhooks.AsNoTracking().SingleAsync(webhook => webhook.Id == id);
    }

    private static CredentialBroker Broker(TimeProvider clock) =>
        new(new CredentialSecrets(Protector, new InstallationCredentialSecrets(new CredentialsConfig())), clients: null!, google: null!, clock);

    [TestMethod]
    public async Task Add_MakesTheGroupASigningKey_AndShowsItOnce()
    {
        // When
        var (webhookId, key) = await AddAsync();

        // Then
        var webhook = await WebhookAsync(webhookId);
        await using var reading = _database.NewContext();
        var credential = await reading.Credentials.AsNoTracking().SingleAsync(candidate => candidate.Id == webhook.SigningKeyId);

        Assert.StartsWith("whsec_", key);
        Assert.HasCount(32, Convert.FromBase64String(key["whsec_".Length..]));
        Assert.AreEqual(CredentialType.SigningKey, credential.Type);
        Assert.AreEqual(_groupId, credential.OwnerId);
        Assert.AreEqual(WebhookSigningKeyIssuer.Namespace, credential.Name.Namespace);
        Assert.AreEqual(key, Protector.Unprotect(Assert.IsInstanceOfType<PortalOrigin>(credential.Origin).Secret!).Token);
        Assert.Contains(CredentialPurpose.Webhook, credential.Purposes);
        Assert.AreEqual(WebhookConnection.Pending, webhook.Connection);
    }

    // Why: reach is the second layer (ADR006); a member of another team holding groups:write must not add a webhook that
    // would be sent this team's events.
    [TestMethod]
    public async Task Add_AsksForReachToTheGroup()
    {
        // Given
        var guard = new TestOwnershipGuard(reaches: false);

        // When
        var adding = () => AddAsync(guard: guard);

        // Then
        await Assert.ThrowsExactlyAsync<ForbiddenException>(adding);
        Assert.Contains(_groupId, guard.Consulted);
    }

    // Why: reading a group's webhooks takes reach, which reading the group does not; the count on its tab would otherwise
    // tell a reader outside its chain what the list refuses them.
    [TestMethod]
    public async Task Count_LeavesOutAGroupTheCallerDoesNotReach_AndCountsNoneAsZero()
    {
        // Given
        await AddAsync();
        var empty = Guid.CreateVersion7();
        await using var reading = _database.NewContext();
        var store = new WebhookReadStore(reading, TimeProvider.System);

        // When
        var reached = await new CountGroupWebhooksQueryHandler(store, new TestOwnershipGuard())
            .Handle(new CountGroupWebhooksQuery([_groupId, empty]), CancellationToken.None);
        var unreached = await new CountGroupWebhooksQueryHandler(store, new TestOwnershipGuard(reaches: false))
            .Handle(new CountGroupWebhooksQuery([_groupId]), CancellationToken.None);

        // Then
        Assert.AreEqual(1, reached[_groupId]);
        Assert.AreEqual(0, reached[empty]);
        Assert.IsEmpty(unreached);
    }

    // Why: a credential is read without reach to its group, and its webhook is not; a signing key's page must not name
    // the webhook, nor offer to rotate it, to a reader the webhook's own list refuses.
    [TestMethod]
    public async Task ASigningKeysWebhook_IsFound_OnlyForACallerWhoReachesItsGroup()
    {
        // Given
        var (webhookId, _) = await AddAsync();
        var keyId = (await WebhookAsync(webhookId)).SigningKeyId;
        await using var reading = _database.NewContext();
        var store = new WebhookReadStore(reading, TimeProvider.System);

        // When
        var reached = await new GetWebhooksBySigningKeyQueryHandler(store, new TestOwnershipGuard())
            .Handle(new GetWebhooksBySigningKeyQuery([keyId, Guid.CreateVersion7()]), CancellationToken.None);
        var unreached = await new GetWebhooksBySigningKeyQueryHandler(store, new TestOwnershipGuard(reaches: false))
            .Handle(new GetWebhooksBySigningKeyQuery([keyId]), CancellationToken.None);

        // Then
        Assert.AreEqual(webhookId, reached.Single().Value.Id);
        Assert.AreEqual(keyId, reached.Single().Key);
        Assert.IsEmpty(unreached);
    }

    [TestMethod]
    public async Task Add_ASecondWebhookPostingToTheSameUrl_IsRefused()
    {
        // Given
        await AddAsync();

        // When
        var adding = () => AddAsync("https://hooks.example.test/a");

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(adding);
    }

    // Why: a receiver that has not taken the new key yet must go on accepting what arrives, so the old key signs too
    // for a day — and the Notifier is issued both.
    [TestMethod]
    public async Task RotatingTheKey_ShowsTheNewOne_AndTheOldOneSignsForADay()
    {
        // Given
        var (webhookId, first) = await AddAsync();
        var clock = TimeProvider.System;

        // When
        string second;
        await using (var context = _database.NewContext())
        {
            second = (await new RotateWebhookSigningKeyCommandHandler(
                    new WebhookRepository(context), new CredentialRepository(context), Protector, new TestOwnershipGuard(),
                    new TestPrincipal(_actorId), clock)
                .Handle(new RotateWebhookSigningKeyCommand(webhookId), CancellationToken.None)).SigningKey;
            await context.SaveChangesAsync();
        }

        // Then
        await using var issuing = _database.NewContext();
        var access = await new IssueWebhookSigningKeyCommandHandler(
                new WebhookRepository(issuing), new CredentialRepository(issuing), Broker(clock),
                new AuditLogRepository(issuing), new TestPrincipal(_actorId))
            .Handle(new IssueWebhookSigningKeyCommand(webhookId, Reason: "deliver"), CancellationToken.None);
        await issuing.SaveChangesAsync();

        Assert.AreNotEqual(first, second);
        Assert.AreEqual(second, access!.Key);
        Assert.AreEqual(first, access.RetiringKey);
        Assert.AreEqual(nameof(CredentialPurpose.Webhook), access.Purpose);
    }

    // Why: every issue of a secret is on the credential's trail, so "who obtained this key, and for what" has an answer.
    [TestMethod]
    public async Task IssuingTheKey_IsAuditedOnTheCredential()
    {
        // Given
        var (webhookId, _) = await AddAsync();
        var keyId = (await WebhookAsync(webhookId)).SigningKeyId;

        // When
        await using (var issuing = _database.NewContext())
        {
            await new IssueWebhookSigningKeyCommandHandler(
                    new WebhookRepository(issuing), new CredentialRepository(issuing), Broker(TimeProvider.System),
                    new AuditLogRepository(issuing), new TestPrincipal(_actorId))
                .Handle(new IssueWebhookSigningKeyCommand(webhookId), CancellationToken.None);
            await issuing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.AuditLog.AnyAsync(entry => entry.EntityId == keyId && entry.EventName == "credential-issued"));
    }

    [TestMethod]
    public async Task Remove_TakesItsKeyAndItsLogWithIt()
    {
        // Given
        var (webhookId, _) = await AddAsync();
        var keyId = (await WebhookAsync(webhookId)).SigningKeyId;
        await using (var owing = _database.NewContext())
        {
            owing.WebhookDeliveries.Add(new WebhookDelivery(
                webhookId, "event-1", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), DateTimeOffset.UtcNow));
            await owing.SaveChangesAsync();
        }

        // When
        await using (var context = _database.NewContext())
        {
            await new RemoveGroupWebhookCommandHandler(
                    new WebhookRepository(context), new CredentialRepository(context), new TestOwnershipGuard(),
                    new TestPrincipal(_actorId))
                .Handle(new RemoveGroupWebhookCommand(webhookId), CancellationToken.None);
            await context.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        Assert.IsFalse(await reading.Webhooks.AnyAsync());
        Assert.IsFalse(await reading.WebhookDeliveries.AnyAsync());
        Assert.IsFalse(await reading.Credentials.AnyAsync(credential => credential.Id == keyId));
    }

    // Why: removed from the credentials page, the key would leave its webhook posting with a key nobody can issue.
    [TestMethod]
    public async Task RemovingTheKeyAsACredential_IsRefused()
    {
        // Given
        var (webhookId, _) = await AddAsync();
        var keyId = (await WebhookAsync(webhookId)).SigningKeyId;

        // When
        await using var context = _database.NewContext();
        var removing = async () => await new RemoveCredentialCommandHandler(
                new CredentialRepository(context), new ExecutionTargetRepository(context), new TestPrincipal(_actorId),
                new TestOwnershipGuard())
            .Handle(new RemoveCredentialCommand(keyId), CancellationToken.None);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(removing);
    }

    // Why: the key belongs to its webhook's group; moved, it would be another group's secret signing this group's events.
    [TestMethod]
    public async Task MovingTheKeyToAnotherOwner_IsRefused()
    {
        // Given
        var (webhookId, _) = await AddAsync();
        var keyId = (await WebhookAsync(webhookId)).SigningKeyId;
        var (_, elsewhere) = TestData.SeedPrincipals(_database.Context, "-elsewhere");

        // When
        await using var context = _database.NewContext();
        var moving = async () => await new ChangeCredentialOwnerCommandHandler(
                new CredentialRepository(context), new ExecutionTargetRepository(context), new GroupRepository(context),
                new TestPrincipal(_actorId), new TestOwnershipGuard())
            .Handle(new ChangeCredentialOwnerCommand(keyId, elsewhere.Id), CancellationToken.None);

        // Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(moving);
    }

    // Why: the Worker's activity is retried after it reported; recording a send twice must leave one attempt and the
    // first time it went.
    [TestMethod]
    public async Task RecordingASend_MarksTheWebhookDelivered_Once()
    {
        // Given
        var (webhookId, _) = await AddAsync();
        var delivery = new WebhookDelivery(
            webhookId, "event-1", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        await using (var owing = _database.NewContext())
        {
            owing.WebhookDeliveries.Add(delivery);
            await owing.SaveChangesAsync();
        }

        // When
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var context = _database.NewContext();
            await new RecordWebhookDeliveryCommandHandler(
                    new WebhookDeliveryRepository(context), new WebhookRepository(context), TimeProvider.System)
                .Handle(new RecordWebhookDeliveryCommand(delivery.Id, "Sent", 200), CancellationToken.None);
            await context.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var recorded = await reading.WebhookDeliveries.AsNoTracking().SingleAsync();
        Assert.AreEqual(WebhookDeliveryStatus.Sent, recorded.Status);
        Assert.AreEqual(1, recorded.Attempts);
        Assert.AreEqual(recorded.SentAt, (await WebhookAsync(webhookId)).LastDeliveredAt);
    }

    [TestMethod]
    public async Task AnAnswerToTheTest_ConnectsIt()
    {
        // Given
        var (webhookId, _) = await AddAsync();

        // When
        await using (var context = _database.NewContext())
        {
            await new ConnectWebhookCommandHandler(new WebhookRepository(context), TimeProvider.System)
                .Handle(new ConnectWebhookCommand(webhookId, "https://hooks.example.test/a"), CancellationToken.None);
            await context.SaveChangesAsync();
        }

        // Then
        Assert.IsTrue((await WebhookAsync(webhookId)).IsConnected);
    }

    // Why: the age is the domain's; a sweep handed an id it should not have must remove nothing, not part of a batch.
    [TestMethod]
    public async Task RemovingDeliveriesNotYetPastTheirAge_IsRefusedWhole()
    {
        // Given
        var (webhookId, _) = await AddAsync();
        var old = new WebhookDelivery(webhookId, "old", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(),
            DateTimeOffset.UtcNow - WebhookDelivery.KeptFor - TimeSpan.FromDays(1));
        var recent = new WebhookDelivery(webhookId, "recent", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(),
            DateTimeOffset.UtcNow);
        await using (var owing = _database.NewContext())
        {
            owing.WebhookDeliveries.AddRange(old, recent);
            await owing.SaveChangesAsync();
        }

        // When
        await using var context = _database.NewContext();
        var handler = new RemoveWebhookDeliveriesPastRetentionCommandHandler(new WebhookDeliveryRepository(context), TimeProvider.System);
        var both = () => handler.Handle(new RemoveWebhookDeliveriesPastRetentionCommand([old.Id, recent.Id]), CancellationToken.None).AsTask();
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(both);
        var removed = await handler.Handle(new RemoveWebhookDeliveriesPastRetentionCommand([old.Id]), CancellationToken.None);
        await context.SaveChangesAsync();

        // Then
        await using var reading = _database.NewContext();
        Assert.AreEqual(1, removed);
        Assert.AreEqual("recent", (await reading.WebhookDeliveries.AsNoTracking().SingleAsync()).EventId);
    }
}
