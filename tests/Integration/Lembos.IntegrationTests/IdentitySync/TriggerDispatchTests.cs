using Lembos.Core.Execution;
using Npgsql;
using Temporalio.Client;

namespace Lembos.IntegrationTests.IdentitySync;

/// <summary>
/// That a committed decision reaches the workflow it owes, and that Identity ends up agreeing.
/// </summary>
/// <remarks>
/// The end-to-end question the durable-trigger design exists to answer, and the one no unit test can: a
/// change is made through the Orchestrator's real API, and the assertion is about the workflow Temporal was
/// asked to run and the row that owed it.
/// <para>
/// The deployed dispatcher is running throughout, and these tests deliberately do not fight it. What they
/// assert is what survives it: the workflow it started, found in Temporal, and the row's absence afterwards.
/// The row itself lives only from the commit to the dispatcher's next pass, and a test that waits to see it
/// fails whenever the pass comes first. What the row holds — its type, its partition, and that it commits
/// with the change — is pinned by <c>TriggerTransactionTests</c> instead, and the workflow id being derived
/// from it by <c>Create_DerivesTheWorkflowIdFromTheRowId</c>.
/// </para>
/// </remarks>
[TestClass]
public class TriggerDispatchTests
{
    // Why: the whole mechanism in one assertion. Inviting somebody is a decision that commits locally and
    // owes work elsewhere, and before this existed the second half simply did not happen — the domain event
    // said the sync was "triggered by the Orchestrator's command handling" and no code anywhere started one.
    [TestMethod]
    public async Task InvitingSomeoneOwesAProvisioningWorkflow()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var temporal = await ConnectTemporalAsync();
        var invitedAt = DateTime.UtcNow;

        // When
        var userId = await InviteAsync(token, cancellationToken);

        // Then — the dispatcher started the provisioning workflow for that person, on the queue that runs it.
        var started = await DispatchedWorkflows.WaitForAsync(
            temporal, PlatformWorkflows.UserProvisioning, "user-provisioning-", userId, invitedAt,
            cancellationToken);

        Assert.AreEqual(PlatformWorkflows.IdentitySyncQueue, started.TaskQueue);
    }

    // Why: the trigger is a handoff and not a log. A row that outlived its dispatch would be a second durable
    // record of work in flight — the thing ADR007 refuses — and it would be started again on the next pass.
    [TestMethod]
    public async Task ADispatchedTriggerIsRemoved()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var temporal = await ConnectTemporalAsync();
        var invitedAt = DateTime.UtcNow;

        var userId = await InviteAsync(token, cancellationToken);

        // Dispatched first, so an empty table means drained and not "never written".
        await DispatchedWorkflows.WaitForAsync(
            temporal, PlatformWorkflows.UserProvisioning, "user-provisioning-", userId, invitedAt,
            cancellationToken);

        // Then — the deployed dispatcher drains it. Waiting rather than asserting immediately because the
        // start is recorded before the row is deleted.
        var drained = await WaitUntilAsync(
            async () => await CountTriggersAsync(userId, cancellationToken) is 0,
            cancellationToken);

        Assert.IsTrue(drained, "the dispatcher must delete a trigger once Temporal has the work");
    }

    // Why: the case that has no status to sweep for, and the reason the aggregate-is-the-outbox argument does
    // not generalise. Nothing about a renamed user says "Identity has not been told".
    [TestMethod]
    public async Task RenamingSomeoneOwesAnIdentitySync()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var temporal = await ConnectTemporalAsync();

        var userId = await InviteAsync(token, cancellationToken);
        await WaitUntilAsync(
            async () => await CountTriggersAsync(userId, cancellationToken) is 0, cancellationToken);

        // When
        var renamedAt = DateTime.UtcNow;
        var renamed = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($id: UUID!, $name: String!) "
            + "{ updateUserName(input: { id: $id, name: $name }) { user { id } errors { __typename ... on Error { message } } } }",
            new { id = userId, name = $"Renamed {Guid.NewGuid():N}" },
            cancellationToken);
        PlatformCalls.AssertMade(renamed);

        // Then — an invitation provisions rather than syncs, so any sync for this person is the rename's.
        var started = await DispatchedWorkflows.WaitForAsync(
            temporal, PlatformWorkflows.UserIdentitySync, "user-identity-sync-", userId, renamedAt,
            cancellationToken);

        Assert.AreEqual(PlatformWorkflows.IdentitySyncQueue, started.TaskQueue);
    }

    // Why: several facts in one commit are one piece of work, and the sync workflow reads current state. A
    // second row would occupy the person's partition and find nothing to do.
    [TestMethod]
    public async Task ArchivingSomeoneOwesExactlyOneSync()
    {
        var cancellationToken = TestContext.CancellationTokenSource.Token;
        var token = await PlatformCalls.GetAdminTokenAsync(cancellationToken);
        var temporal = await ConnectTemporalAsync();

        var userId = await InviteAsync(token, cancellationToken);
        await WaitUntilAsync(
            async () => await CountTriggersAsync(userId, cancellationToken) is 0, cancellationToken);

        // When
        var archivedAt = DateTime.UtcNow;
        var archived = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($id: UUID!) { archiveUser(input: { id: $id }) { user { id status } errors { __typename ... on Error { message } } } }",
            new { id = userId },
            cancellationToken);
        PlatformCalls.AssertMade(archived);

        var started = await DispatchedWorkflows.WaitForAsync(
            temporal, PlatformWorkflows.UserIdentitySync, "user-identity-sync-", userId, archivedAt,
            cancellationToken);

        Assert.AreEqual(PlatformWorkflows.IdentitySyncQueue, started.TaskQueue);
    }

    // ── Helpers ──

    private static Task<TemporalClient> ConnectTemporalAsync() =>
        TemporalClient.ConnectAsync(LembosApp.TemporalConnection());

    private static async Task<Guid> InviteAsync(string token, CancellationToken cancellationToken)
    {
        var unique = Guid.NewGuid().ToString("N")[..12];

        var response = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($name: String!, $email: String!) "
            + "{ inviteUser(input: { name: $name, email: $email }) { user { id } errors { __typename ... on Error { message } } } }",
            new { name = $"Trigger Test {unique}", email = $"trigger-{unique}@lembos.test" },
            cancellationToken);

        PlatformCalls.AssertMade(response);

        return response.GetProperty("data").GetProperty("inviteUser").GetProperty("user").GetProperty("id").GetGuid();
    }

    /// <summary>The triggers still owed for <paramref name="userId"/>.</summary>
    /// <remarks>
    /// Read straight from the table rather than through an API, because the table is the claim under test and
    /// nothing exposes it — deliberately. It is not a queue anybody subscribes to.
    /// </remarks>
    private static async Task<int> CountTriggersAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            """SELECT COUNT(*) FROM "WorkflowTriggers" WHERE "PartitionKey" = @partition""";
        command.Parameters.AddWithValue("partition", $"user-{userId}");

        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task<bool> WaitUntilAsync(
        Func<Task<bool>> condition, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
                return true;

            await Task.Delay(250, cancellationToken);
        }

        return false;
    }

    public required TestContext TestContext { get; set; }
}
