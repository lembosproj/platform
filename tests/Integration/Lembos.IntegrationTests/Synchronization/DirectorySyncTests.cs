using System.Net.Http.Json;
using Lembos.Platform.Worker.Workflows.DirectorySync;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Npgsql;

namespace Lembos.IntegrationTests.Synchronization;

/// <summary>
/// The directory sync, end to end, against the running platform.
/// </summary>
/// <remarks>
/// This is the test the whole external-worker design was for. Onboarding used to run inside the Orchestrator
/// as a principal holding every permission and skipping the ownership layer outright; here the same work is
/// done by a process outside both services, over HTTP, carrying nothing but the Provisioner role. If any of
/// these pass, the bypass is genuinely unnecessary — which is what stage 7 then relies on to delete it.
/// <para>
/// The one substitution is the directory itself. Everything else — the workflow, the activities, the token
/// acquisition, the Identity admin API, the Orchestrator's command pipeline and its audit interceptor — is
/// what ships.
/// </para>
/// </remarks>
[TestClass]
public class DirectorySyncTests
{
    public TestContext TestContext { get; set; } = null!;

    private static DirectoryMember Member(string handle) =>
        new(ExternalId: $"ext-{handle}", Email: $"{handle}@directory.test", DisplayName: $"Directory {handle}");

    /// <summary>A roster of distinct people, sized by the caller.</summary>
    private static DirectoryMember[] Roster(string prefix, int count) =>
        [.. Enumerable.Range(1, count).Select(index => Member($"{prefix}-{index}"))];

    private async Task<IReadOnlyList<ProvisionedAccount>> AccountsAsync(DirectorySyncHarness harness)
    {
        var accounts = await harness.IdentityInternal.GetFromJsonAsync<List<ProvisionedAccount>>(
            $"admin/accounts?provider={Uri.EscapeDataString(harness.Provider)}", TestContext.CancellationToken);

        return accounts ?? [];
    }

    /// <summary>The name and address the Orchestrator holds for a principal.</summary>
    private async Task<(string Name, string Email)> ProfileOfAsync(Guid id)
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """SELECT "Name", "Email" FROM "Principals" WHERE "Id" = @id""", connection);

        command.Parameters.AddWithValue("id", id);

        await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);

        Assert.IsTrue(await reader.ReadAsync(TestContext.CancellationToken), $"No principal exists at {id}.");

        return (reader.GetString(0), reader.GetString(1));
    }

    /// <summary>The status the Orchestrator holds for a principal, or null when it holds none.</summary>
    private async Task<(string Discriminator, string Status)?> PrincipalAsync(Guid id)
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """SELECT "Discriminator", "Status" FROM "Principals" WHERE "Id" = @id""", connection);
        command.Parameters.AddWithValue("id", id);

        await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);

        return await reader.ReadAsync(TestContext.CancellationToken)
            ? (reader.GetString(0), reader.GetString(1))
            : null;
    }

    private async Task<long> AuditEntriesAsync(Guid entityId)
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """SELECT COUNT(*) FROM "AuditLog" WHERE "EntityId" = @id""", connection);
        command.Parameters.AddWithValue("id", entityId);

        return (long)(await command.ExecuteScalarAsync(TestContext.CancellationToken))!;
    }

    // Why: the claim the whole design rests on — one person, one identifier, on both sides. Identity mints it
    // and the Orchestrator adopts it (ADR007). If these ever diverged, a signed-in user's token would carry a
    // `sub` naming a row the Orchestrator does not have, and every write they made would fail on the actor
    // foreign key rather than anywhere the mistake would be visible.
    [TestMethod]
    public async Task AJoinerIsProvisionedOnBothSidesUnderOneIdentifier()
    {
        await using var harness = await DirectorySyncHarness.StartAsync();

        var joiner = Member($"joiner-{Guid.NewGuid():N}");
        harness.Directory.Contains(joiner);

        var result = await harness.SyncAsync(TestContext.CancellationToken);

        Assert.AreEqual(1, result.RosterSize);
        Assert.AreEqual(1, result.Provisioned);
        Assert.IsFalse(result.DeprovisioningRefused);

        var accounts = await AccountsAsync(harness);
        var account = accounts.SingleOrDefault(a => a.ExternalId == joiner.ExternalId);

        Assert.IsNotNull(account, "Identity holds no account for the directory member.");
        Assert.AreEqual("Active", account.Status);

        var principal = await PrincipalAsync(account.Id);

        Assert.IsNotNull(principal,
            $"The Orchestrator has no principal at {account.Id}, the identifier Identity minted.");

        // A person, not a machine: provisioning through the service-account path must still produce a User.
        Assert.AreEqual("User", principal.Value.Discriminator);
        Assert.AreEqual("Active", principal.Value.Status);

        // The slot the unlink and password guards key on. Recorded rather than inferred from the external
        // login, because unlinking that login is exactly what those guards refuse — an account inferred to
        // be directory-sourced would stop being so at the moment somebody tried to detach it.
        Assert.AreEqual(harness.Provider, await DirectoryProviderOfAsync(account.Id),
            "The account was provisioned from a directory and does not say so, so nothing prevents it "
            + "being given a password or severed from the directory that governs it.");
    }

    /// <summary>What Identity recorded as the directory this account came from.</summary>
    private async Task<string?> DirectoryProviderOfAsync(Guid accountId)
    {
        await using var connection = new NpgsqlConnection(LembosApp.IdentityConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """SELECT "DirectoryProvider" FROM "AspNetUsers" WHERE "Id" = @id""", connection);
        command.Parameters.AddWithValue("id", accountId);

        return await command.ExecuteScalarAsync(TestContext.CancellationToken) as string;
    }

    // Why: activities are delivered at least once, so the second delivery is not an edge case — it is the
    // normal consequence of a worker restarting mid-run. Both writes are idempotent by identifier, and this
    // is what proves it: a second sync over an unchanged roster must be a no-op rather than a duplicate
    // account or a conflict on the email uniqueness check.
    [TestMethod]
    public async Task ASecondSyncOverAnUnchangedRosterProvisionsNobodyAgain()
    {
        await using var harness = await DirectorySyncHarness.StartAsync();

        harness.Directory.Contains(Roster($"steady-{Guid.NewGuid():N}", 2));

        var first = await harness.SyncAsync(TestContext.CancellationToken);
        var second = await harness.SyncAsync(TestContext.CancellationToken);

        Assert.AreEqual(2, first.Provisioned);
        Assert.AreEqual(0, second.Provisioned, "The second run re-provisioned members it had already created.");
        Assert.AreEqual(0, second.Archived);

        Assert.HasCount(2, await AccountsAsync(harness));
    }

    // Why: a sync that only added and removed people would leave the roster right and every record in it
    // slowly wrong. Names, addresses and roles are the directory's, and all three change while a person stays
    // exactly the same — so every run has to bring the people it already knows back into agreement, not only
    // the ones arriving for the first time.
    [TestMethod]
    public async Task AnExistingMembersDetailsAreBroughtBackIntoAgreement()
    {
        await using var harness = await DirectorySyncHarness.StartAsync();

        var handle = $"renamed-{Guid.NewGuid():N}";
        var before = Member(handle);

        harness.Directory.Contains(before);
        var first = await harness.SyncAsync(TestContext.CancellationToken);
        Assert.AreEqual(1, first.Provisioned);

        var account = (await AccountsAsync(harness)).Single(a => a.ExternalId == before.ExternalId);

        // The same person, under the same external id, with everything else changed — which is what a
        // directory reports when somebody publishes their real name or an address for the first time.
        harness.Directory.Contains(before with
        {
            DisplayName = "Ada Lovelace",
            Email = $"ada.{handle}@directory.test"
        });

        var second = await harness.SyncAsync(TestContext.CancellationToken);

        Assert.AreEqual(0, second.Provisioned, "The same person was provisioned a second time.");
        Assert.AreEqual(0, second.Archived, "Somebody was archived by a run that onboarded nobody.");
        Assert.AreEqual(1, second.Reconciled, "The existing member was not reconciled.");

        Assert.AreEqual(("Ada Lovelace", $"ada.{handle}@directory.test"), await ProfileOfAsync(account.Id));
    }

    // Why: deprovisioning is the capability self-registration never had, and the reason the directory is
    // authoritative at all. Archived rather than deleted, on both sides — the audit trail the person authored
    // has to outlive their access, which is exactly what the restricted actor foreign key is there to enforce.
    [TestMethod]
    public async Task ALeaverIsArchivedOnBothSidesAndTheirAuditTrailSurvives()
    {
        await using var harness = await DirectorySyncHarness.StartAsync();

        var roster = Roster($"leaver-{Guid.NewGuid():N}", 6);
        harness.Directory.Contains(roster);

        await harness.SyncAsync(TestContext.CancellationToken);

        var leaver = roster[0];
        var leaverAccount = (await AccountsAsync(harness))
            .Single(account => account.ExternalId == leaver.ExternalId);

        // Written while they were still a member, so there is something to outlive them.
        var entriesBefore = await AuditEntriesAsync(leaverAccount.Id);
        Assert.IsGreaterThan(0, entriesBefore, "Provisioning recorded no audit entry to preserve.");

        // One departure out of six: under MaxAbsolute and under a roster the guard is willing to believe.
        harness.Directory.Contains([.. roster.Skip(1)]);

        var result = await harness.SyncAsync(TestContext.CancellationToken);

        Assert.IsFalse(result.DeprovisioningRefused, "The guard refused a single, plausible departure.");
        Assert.AreEqual(1, result.Archived);

        var after = (await AccountsAsync(harness))
            .Single(account => account.Id == leaverAccount.Id);

        Assert.AreEqual("Disabled", after.Status, "Identity would still let the leaver sign in.");

        var principal = await PrincipalAsync(leaverAccount.Id);

        Assert.IsNotNull(principal, "The Orchestrator deleted the principal instead of archiving it.");
        Assert.AreEqual("Archived", principal.Value.Status);

        Assert.IsGreaterThanOrEqualTo(
            entriesBefore, await AuditEntriesAsync(leaverAccount.Id),
            "Archiving destroyed audit entries the leaver authored.");
    }

    // Why: THE test for the guard. A truncated or unauthorized directory read returns an empty list, which is
    // indistinguishable from everyone leaving at once — and archiving is undone by hand, one principal at a
    // time. So an empty snapshot must be treated as evidence about the snapshot, never about the organisation.
    [TestMethod]
    public async Task AnEmptySnapshotArchivesNobody()
    {
        await using var harness = await DirectorySyncHarness.StartAsync();

        var roster = Roster($"truncated-{Guid.NewGuid():N}", 3);
        harness.Directory.Contains(roster);

        await harness.SyncAsync(TestContext.CancellationToken);

        // What a failed page, an expired installation token, or a revoked App all look like from here.
        harness.Directory.Contains();

        var result = await harness.SyncAsync(TestContext.CancellationToken);

        Assert.IsTrue(result.DeprovisioningRefused, "The sync believed an empty directory.");
        Assert.AreEqual(0, result.Archived);

        var accounts = await AccountsAsync(harness);

        Assert.HasCount(3, accounts);
        Assert.IsTrue(
            accounts.All(account => account.Status == "Active"),
            "An empty snapshot disabled accounts that a truncated read only appeared to remove.");
    }

    // Why: the guard has to refuse a large partial read as well as an empty one — a page that returns two of
    // twelve members is likelier than an organisation losing ten people between two runs fifteen minutes
    // apart. This pins the absolute ceiling, which is the limb that catches a shrink the ratio would allow.
    [TestMethod]
    public async Task AnImplausibleShrinkArchivesNobody()
    {
        await using var harness = await DirectorySyncHarness.StartAsync();

        var roster = Roster($"shrunk-{Guid.NewGuid():N}", 8);
        harness.Directory.Contains(roster);

        await harness.SyncAsync(TestContext.CancellationToken);

        // Six departures at once: past MaxAbsolute, and well past the share of eight the ratio permits.
        harness.Directory.Contains([.. roster.Take(2)]);

        var result = await harness.SyncAsync(TestContext.CancellationToken);

        Assert.IsTrue(result.DeprovisioningRefused);
        Assert.AreEqual(0, result.Archived);

        Assert.IsTrue(
            (await AccountsAsync(harness)).All(account => account.Status == "Active"));
    }

    // Why: refusing to archive must not also refuse to onboard. The two halves fail independently — a
    // truncated read is a reason to distrust departures, not a reason to leave a new joiner unable to sign in
    // — and a guard that halted the whole run would turn a transient read error into a stalled onboarding
    // queue nobody notices until someone complains.
    [TestMethod]
    public async Task ARefusedRunStillProvisionsJoiners()
    {
        await using var harness = await DirectorySyncHarness.StartAsync();

        var roster = Roster($"mixed-{Guid.NewGuid():N}", 8);
        harness.Directory.Contains(roster);

        await harness.SyncAsync(TestContext.CancellationToken);

        var joiner = Member($"mixed-joiner-{Guid.NewGuid():N}");

        // Two of the original eight, plus somebody new: the departures are refused, the arrival is not.
        harness.Directory.Contains([.. roster.Take(2), joiner]);

        var result = await harness.SyncAsync(TestContext.CancellationToken);

        Assert.IsTrue(result.DeprovisioningRefused);
        Assert.AreEqual(0, result.Archived);
        Assert.AreEqual(1, result.Provisioned, "The guard stopped onboarding as well as deprovisioning.");

        var accounts = await AccountsAsync(harness);

        Assert.HasCount(9, accounts);
        Assert.Contains(account => account.ExternalId == joiner.ExternalId, accounts);
    }
}
