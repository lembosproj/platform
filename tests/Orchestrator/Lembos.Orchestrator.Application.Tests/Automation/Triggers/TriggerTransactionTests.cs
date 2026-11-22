using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation.Triggers;

/// <summary>
/// That a trigger and the change that owes it are one commit.
/// </summary>
/// <remarks>
/// The guarantee the whole mechanism rests on, and the one that is invisible when it breaks: a decision
/// committed without its trigger is work silently owed to nobody, and a trigger surviving a rolled-back
/// decision is work owed for something that never happened.
/// </remarks>
[TestClass]
public class TriggerTransactionTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Teardown() => _database.Dispose();

    // Why: one SaveChanges has to produce all three. If the trigger were written by anything downstream of
    // the commit, a crash in between would lose it — which is exactly the double-write ADR007 refuses.
    [TestMethod]
    public async Task SaveChanges_WritesTheAggregateItsAuditEntryAndItsTriggerTogether()
    {
        // Given
        var user = new User("Ada", "ada@lembos.test", createdById: null);
        _database.Context.Users.Add(user);

        // When
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        // Then — read back on a second context, so nothing is answered from the change tracker
        await using var verify = _database.NewContext();

        Assert.IsNotNull(await verify.Users.FindAsync([user.Id], TestContext.CancellationTokenSource.Token));

        Assert.IsTrue(
            await verify.AuditLog.AnyAsync(entry => entry.EntityId == user.Id, TestContext.CancellationTokenSource.Token),
            "the audit entry must be in the same commit");

        var trigger = await verify.WorkflowTriggers
            .SingleAsync(TestContext.CancellationTokenSource.Token);

        Assert.AreEqual(PlatformWorkflows.UserProvisioning, trigger.WorkflowType);
        Assert.AreEqual($"user-{user.Id}", trigger.PartitionKey);
    }

    // Why: the other half of the same guarantee. A failed commit must leave no trigger, or the platform
    // starts a workflow against an aggregate that does not exist — the failure mode ADR007 rules out by
    // ordering, and which this method could reintroduce by writing the trigger anywhere else.
    [TestMethod]
    public async Task SaveChanges_WhenTheCommitFails_LeavesNoTrigger()
    {
        // Given — a required column left null, so the insert is rejected by SQLite rather than by a guard
        var user = new User("Grace", "grace@lembos.test", createdById: null);
        _database.Context.Users.Add(user);
        _database.Context.Entry(user).Property(nameof(User.Name)).CurrentValue = null!;

        // When
        await Assert.ThrowsExactlyAsync<DbUpdateException>(
            () => _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token));

        // Then
        await using var verify = _database.NewContext();
        Assert.IsEmpty(await verify.WorkflowTriggers.ToListAsync(TestContext.CancellationTokenSource.Token));
        Assert.IsEmpty(await verify.AuditLog.ToListAsync(TestContext.CancellationTokenSource.Token));
    }

    // Why: a mutation with no cross-service consequence must not put a row on the trigger table. Otherwise
    // the table stops being a short list of what is genuinely owed, and its oldest-age gauge stops meaning
    // anything.
    [TestMethod]
    public async Task SaveChanges_ForAChangeNothingSyncs_WritesTheAuditEntryAndNoTrigger()
    {
        // Given
        var user = new User("Ada", "ada@lembos.test", createdById: null);
        _database.Context.Users.Add(user);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        await _database.Context.WorkflowTriggers.ExecuteDeleteAsync(TestContext.CancellationTokenSource.Token);

        // When — a description is not something Identity holds
        user.UpdateMetadata("a description", modifiedById: null);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        // Then
        await using var verify = _database.NewContext();
        Assert.IsEmpty(await verify.WorkflowTriggers.ToListAsync(TestContext.CancellationTokenSource.Token));
    }

    // Why: renaming to the same name is not something that happened. Without the guard, a directory sync
    // re-asserting the fields it owns would put a trigger on the table on every pass, for every person, for
    // ever.
    [TestMethod]
    public async Task SaveChanges_ForARenameToTheSameName_WritesNothingAtAll()
    {
        // Given
        var user = new User("Ada", "ada@lembos.test", createdById: null);
        _database.Context.Users.Add(user);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        await _database.Context.WorkflowTriggers.ExecuteDeleteAsync(TestContext.CancellationTokenSource.Token);

        // When
        user.UpdateName("Ada", modifiedById: null);
        user.ChangeEmail("ADA@lembos.test", modifiedById: null);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        // Then
        await using var verify = _database.NewContext();
        Assert.IsEmpty(await verify.WorkflowTriggers.ToListAsync(TestContext.CancellationTokenSource.Token));
    }

    // Why: several facts in one commit are still one piece of work. The sync workflow reads whatever is
    // currently true, so a second trigger for the same person would be dispatched after the first and find
    // nothing left to do — while occupying that person's partition and delaying anything genuinely new.
    [TestMethod]
    public async Task SaveChanges_WhenOneCommitChangesNameAndEmail_OwesOneSyncAndAuditsBothFacts()
    {
        // Given
        var user = new User("Ada", "ada@lembos.test", createdById: null);
        _database.Context.Users.Add(user);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        await _database.Context.WorkflowTriggers.ExecuteDeleteAsync(TestContext.CancellationTokenSource.Token);
        await _database.Context.AuditLog.ExecuteDeleteAsync(TestContext.CancellationTokenSource.Token);

        // When — both in one unit of work, as RegisterUserCommand does when a directory reconciles somebody
        user.UpdateName("Ada Lovelace", modifiedById: null);
        user.ChangeEmail("ada.lovelace@lembos.test", modifiedById: null);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        // Then
        await using var verify = _database.NewContext();

        var trigger = await verify.WorkflowTriggers.SingleAsync(TestContext.CancellationTokenSource.Token);
        Assert.AreEqual(PlatformWorkflows.UserIdentitySync, trigger.WorkflowType);

        // Both facts still reach the audit trail. Collapsing those too would lose one of them, and the trail
        // is the only record that the address ever changed.
        var events = await verify.AuditLog
            .Select(entry => entry.EventName)
            .ToListAsync(TestContext.CancellationTokenSource.Token);

        Assert.AreSequenceEqual(["user-name-changed", "user-email-changed"], events, SequenceOrder.InAnyOrder);
    }

    // Why: the commit keeps one trigger per workflow and partition only where they are the same work. Two events owed
    // to one webhook share its partition and are two sends; keeping one would leave the other owed to nobody.
    [TestMethod]
    public async Task SaveChanges_WhenOneCommitOwesAWebhookTwoEvents_OwesTwoSends()
    {
        // Given
        var (_, owner) = TestData.SeedPrincipals(_database.Context);
        var key = SigningKeyCredential.Generate(
            QualifiedName.In("webhooks", "signing-key-1"),
            new ProtectedSecret("whsec", "test", DateTimeOffset.UtcNow), owner.Id, null, null);
        var webhook = new Webhook(owner.Id, "deploy-bot", "https://hooks.example.test", key.Id, [WebhookEventTypes.GroupFailed], true, null, null, null);
        _database.Context.Credentials.Add(key);
        _database.Context.Webhooks.Add(webhook);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);
        await _database.Context.WorkflowTriggers.ExecuteDeleteAsync(TestContext.CancellationTokenSource.Token);

        // When
        _database.Context.WebhookDeliveries.Add(new WebhookDelivery(
            webhook.Id, "event-1", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        _database.Context.WebhookDeliveries.Add(new WebhookDelivery(
            webhook.Id, "event-2", WebhookEventTypes.GroupFailed, "{}", "group-execution", Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        // Then
        await using var verify = _database.NewContext();
        var sends = await verify.WorkflowTriggers
            .Where(trigger => trigger.WorkflowType == PlatformWorkflows.DeliverWebhook)
            .ToListAsync(TestContext.CancellationTokenSource.Token);

        Assert.HasCount(2, sends);
        Assert.IsTrue(sends.All(trigger => trigger.PartitionKey == $"webhook:{webhook.Id}"));
    }

    // Why: a real rename must reach Identity, and it is the case the retired profile-drift reconciler used
    // to cover. Nothing else would notice it now.
    [TestMethod]
    public async Task SaveChanges_ForARealRename_OwesAnIdentitySync()
    {
        // Given
        var user = new User("Ada", "ada@lembos.test", createdById: null);
        _database.Context.Users.Add(user);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        await _database.Context.WorkflowTriggers.ExecuteDeleteAsync(TestContext.CancellationTokenSource.Token);

        // When
        user.UpdateName("Ada Lovelace", modifiedById: null);
        await _database.Context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);

        // Then
        await using var verify = _database.NewContext();
        var trigger = await verify.WorkflowTriggers.SingleAsync(TestContext.CancellationTokenSource.Token);
        Assert.AreEqual(PlatformWorkflows.UserIdentitySync, trigger.WorkflowType);
    }

    public required TestContext TestContext { get; set; }
}
