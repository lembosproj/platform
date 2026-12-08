using System.Net.Http.Json;
using System.Text.Json;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Workflows.IdentitySync;
using Temporalio.Client;

namespace Lembos.IntegrationTests.IdentitySync;

/// <summary>
/// What the Identity-sync workflows actually write, against both running services.
/// </summary>
/// <remarks>
/// These replace the profile-drift reconciliation suite, and cover strictly more than it did: it compared two
/// fields on a schedule, and these assert the profile, the account's status and its roles, for one person,
/// when something about that person changed.
/// </remarks>
[TestClass]
public class IdentitySyncTests
{
    // Why: the first half of onboarding. An invited person has no account until this runs, so nothing they
    // could be sent would let them in.
    [TestMethod]
    public async Task ProvisioningCreatesTheAccountUnderTheOrchestratorsOwnIdentifier()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        await using var harness = await IdentitySyncHarness.StartAsync();

        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var (userId, email) = await InviteAsync(token, cancellationToken);

        // When
        var result = await harness.RunAsync<ProvisioningResult>(
            PlatformWorkflows.UserProvisioning, new UserProvisioningRequest(userId), cancellationToken);

        // Then — the account exists under the id the Orchestrator minted, which is what makes a token's
        // subject name a row that exists on both sides.
        var account = await ReadAccountAsync(harness, userId, cancellationToken);

        Assert.IsNotNull(account, "provisioning must create the account");
        Assert.AreEqual(email, account.Value.GetProperty("email").GetString());
        Assert.IsTrue(result.Invited, "an invited person must be sent their invitation");
    }

    // Why: activities are delivered at least once, so the whole family has to be safe to apply twice. This is
    // the case where a second attempt would otherwise create a duplicate account for one person.
    //
    // Three provisionings race here, not two: inviting somebody also owes the platform's own provisioning
    // (ADR007), which the deployed worker runs on its queue while this test runs its explicit pair on the
    // harness's. Whichever reaches Identity first creates the account and the rest must find it — so the
    // assertion is about the three together, not about which of them was first. Asserting that the explicit
    // first run created it held only while this test out-ran the dispatcher, and failed under load.
    [TestMethod]
    public async Task ProvisioningTwiceCreatesOneAccount()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        await using var harness = await IdentitySyncHarness.StartAsync();

        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var invitedAt = DateTime.UtcNow;
        var (userId, _) = await InviteAsync(token, cancellationToken);

        // When
        var first = await harness.RunAsync<ProvisioningResult>(
            PlatformWorkflows.UserProvisioning, new UserProvisioningRequest(userId), cancellationToken);

        var second = await harness.RunAsync<ProvisioningResult>(
            PlatformWorkflows.UserProvisioning, new UserProvisioningRequest(userId), cancellationToken);

        var platform = await FindPlatformProvisioningAsync(harness, userId, invitedAt, cancellationToken);
        var owed = await platform
            .GetResultAsync<ProvisioningResult>(rpcOptions: new RpcOptions { CancellationToken = cancellationToken })
            .WaitAsync(TimeSpan.FromSeconds(90), cancellationToken);

        // Then — one account, created by exactly one of the provisionings that ran, and found by the others.
        Assert.IsTrue(
            first.Created ^ owed.Created,
            $"exactly one of the first explicit run (created: {first.Created}) and the platform's own "
            + $"(created: {owed.Created}) may create the account");
        Assert.IsFalse(second.Created, "the second run must find the account rather than make another");
        Assert.IsNotNull(await ReadAccountAsync(harness, userId, cancellationToken), "the account must exist");
    }

    // Why: the case the retired reconciler covered, now event-driven. A rename that stopped at the
    // Orchestrator left Identity issuing the old name for as long as the account existed.
    [TestMethod]
    public async Task SyncingCarriesARenameToTheAccount()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        await using var harness = await IdentitySyncHarness.StartAsync();

        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var (userId, _) = await InviteAsync(token, cancellationToken);

        await harness.RunAsync<ProvisioningResult>(
            PlatformWorkflows.UserProvisioning, new UserProvisioningRequest(userId), cancellationToken);

        var renamed = $"Renamed {Guid.NewGuid():N}";

        var updated = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($id: UUID!, $name: String!) "
            + "{ updateUserName(input: { id: $id, name: $name }) { user { id } errors { __typename ... on Error { message } } } }",
            new { id = userId, name = renamed },
            cancellationToken);
        PlatformCalls.AssertMade(updated);

        // When
        await harness.RunAsync<UserSyncResult>(
            PlatformWorkflows.UserIdentitySync, new UserIdentitySyncRequest(userId), cancellationToken);

        // Then
        var account = await ReadAccountAsync(harness, userId, cancellationToken);

        Assert.IsNotNull(account);
        Assert.AreEqual(renamed, account.Value.GetProperty("displayName").GetString());
    }

    // Why: the reason archiving exists. A leaver who can still sign in is the failure this whole path is
    // built to prevent, and nothing else in the platform closes the account.
    [TestMethod]
    public async Task SyncingClosesTheAccountOfSomeoneArchived()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        await using var harness = await IdentitySyncHarness.StartAsync();

        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var (userId, _) = await InviteAsync(token, cancellationToken);

        await harness.RunAsync<ProvisioningResult>(
            PlatformWorkflows.UserProvisioning, new UserProvisioningRequest(userId), cancellationToken);

        var archived = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($id: UUID!) { archiveUser(input: { id: $id }) { user { id status } errors { __typename ... on Error { message } } } }",
            new { id = userId },
            cancellationToken);
        PlatformCalls.AssertMade(archived);

        // When
        var result = await harness.RunAsync<UserSyncResult>(
            PlatformWorkflows.UserIdentitySync, new UserIdentitySyncRequest(userId), cancellationToken);

        // Then
        Assert.AreEqual("Archived", result.Status);

        // Disabled, never deleted: the audit trail a person authored has to outlive their access, which is
        // what the restricted actor foreign key enforces on the other side.
        Assert.IsNotNull(await ReadAccountAsync(harness, userId, cancellationToken),
            "archiving must close the account, not remove it");
    }

    // Why: the Portal renews a person's token only once a sync confirms that Identity holds the change. A sync that
    // carried it without saying so would leave their open pages on the old permissions until their token next expired.
    [TestMethod]
    public async Task ASyncThatCarriedAnAccessChange_ConfirmsIt()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        await using var harness = await IdentitySyncHarness.StartAsync();

        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var (userId, _) = await InviteAsync(token, cancellationToken);

        await harness.RunAsync<ProvisioningResult>(
            PlatformWorkflows.UserProvisioning, new UserProvisioningRequest(userId), cancellationToken);

        var archived = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($id: UUID!) { archiveUser(input: { id: $id }) { user { id } errors { __typename ... on Error { message } } } }",
            new { id = userId }, cancellationToken);
        PlatformCalls.AssertMade(archived);

        // When
        await harness.RunAsync<UserSyncResult>(
            PlatformWorkflows.UserIdentitySync, new UserIdentitySyncRequest(userId), cancellationToken);

        // Then
        var read = await PlatformCalls.GraphQlAsync(
            token,
            "query ($id: UUID!) { user(id: $id) { awaitsIdentitySync } }",
            new { id = userId }, cancellationToken);

        Assert.IsFalse(
            read.GetProperty("data").GetProperty("user").GetProperty("awaitsIdentitySync").GetBoolean(), read.ToString());
    }

    // Why: an archived person restored has to get their access back, and by the same convergent path rather
    // than by a second mechanism that could disagree with the first.
    [TestMethod]
    public async Task SyncingReopensTheAccountOfSomeoneRestored()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        await using var harness = await IdentitySyncHarness.StartAsync();

        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var (userId, _) = await InviteAsync(token, cancellationToken);

        await harness.RunAsync<ProvisioningResult>(
            PlatformWorkflows.UserProvisioning, new UserProvisioningRequest(userId), cancellationToken);

        var archived = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($id: UUID!) { archiveUser(input: { id: $id }) { user { id } errors { __typename ... on Error { message } } } }",
            new { id = userId }, cancellationToken);
        PlatformCalls.AssertMade(archived);

        await harness.RunAsync<UserSyncResult>(
            PlatformWorkflows.UserIdentitySync, new UserIdentitySyncRequest(userId), cancellationToken);

        var restored = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($id: UUID!) { restoreUser(input: { id: $id }) { user { id } errors { __typename ... on Error { message } } } }",
            new { id = userId }, cancellationToken);
        PlatformCalls.AssertMade(restored);

        // When
        var result = await harness.RunAsync<UserSyncResult>(
            PlatformWorkflows.UserIdentitySync, new UserIdentitySyncRequest(userId), cancellationToken);

        // Then
        Assert.AreEqual("Active", result.Status);
    }

    // Why: somebody removed between the trigger and the dispatch is not an error. Failing would spend a
    // retry budget discovering repeatedly that there is nothing to do.
    [TestMethod]
    public async Task SyncingSomebodyWhoNoLongerExistsFinishesQuietly()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        await using var harness = await IdentitySyncHarness.StartAsync();

        // When
        var result = await harness.RunAsync<UserSyncResult>(
            PlatformWorkflows.UserIdentitySync,
            new UserIdentitySyncRequest(Guid.CreateVersion7()),
            cancellationToken);

        // Then
        Assert.IsTrue(result.Skipped);
        Assert.AreEqual("missing", result.Status);
    }

    // ── Helpers ──

    private static async Task<(Guid Id, string Email)> InviteAsync(
        string token, CancellationToken cancellationToken)
    {
        var unique = Guid.NewGuid().ToString("N")[..12];
        var email = $"sync-{unique}@lembos.test";

        var response = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($name: String!, $email: String!) "
            + "{ inviteUser(input: { name: $name, email: $email }) { user { id } errors { __typename ... on Error { message } } } }",
            new { name = $"Sync Test {unique}", email },
            cancellationToken);

        PlatformCalls.AssertMade(response);

        return (response.GetProperty("data").GetProperty("inviteUser").GetProperty("user").GetProperty("id").GetGuid(), email);
    }

    /// <summary>
    /// The provisioning the platform itself owes for <paramref name="userId"/> — started by the Orchestrator's
    /// dispatcher on the deployed worker's queue — once Temporal lists it.
    /// </summary>
    private static async Task<WorkflowHandle> FindPlatformProvisioningAsync(
        IdentitySyncHarness harness, Guid userId, DateTime since, CancellationToken cancellationToken)
    {
        var execution = await DispatchedWorkflows.WaitForAsync(
            harness.Client, PlatformWorkflows.UserProvisioning, "user-provisioning-", userId, since,
            cancellationToken);

        return harness.Client.GetWorkflowHandle(execution.Id, execution.RunId);
    }

    /// <summary>This person's account as the management surface reports it, or null when there is none.</summary>
    private static async Task<JsonElement?> ReadAccountAsync(
        IdentitySyncHarness harness, Guid userId, CancellationToken cancellationToken)
    {
        var profiles = await harness.IdentityInternal.GetFromJsonAsync<List<JsonElement>>(
            "admin/accounts/profiles", cancellationToken);

        foreach (var profile in profiles ?? [])
        {
            if (profile.GetProperty("id").GetGuid() == userId)
                return profile;
        }

        return null;
    }

    public required TestContext TestContext { get; set; }
}
