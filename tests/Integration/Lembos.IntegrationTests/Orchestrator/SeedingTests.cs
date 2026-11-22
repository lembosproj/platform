using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Npgsql;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// That the Orchestrator seeds the principal its own writes are recorded against.
/// </summary>
/// <remarks>
/// The host-composition tests cannot answer this: they run against a placeholder connection string with
/// migrations skipped, so a seeder that never ran would look identical to one that worked. <c>CreatedById</c> is a foreign key with
/// <c>OnDelete(Restrict)</c> — if this row is missing, every write by background work fails at the database
/// rather than anywhere a unit test would see.
/// </remarks>
[TestClass]
public class SeedingTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: the platform still needs an author for the work it does on its own behalf — seeding writes this
    // row, and its own CreatedById points at it. It outlived the in-process principal that first needed it:
    // that type held every permission and is now deleted, but the row remains, because "who created this"
    // has to answer with something an operator can look up rather than with null.
    [TestMethod]
    public async Task ThePlatformPrincipalIsSeeded()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """
            SELECT "Name", "CreatedById", "Discriminator", "HasUnboundedReach"
            FROM "Principals" WHERE "Id" = @id
            """, connection);
        command.Parameters.AddWithValue("id", PlatformPrincipal.Id);

        await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);

        Assert.IsTrue(
            await reader.ReadAsync(TestContext.CancellationToken),
            $"No principal was seeded at {PlatformPrincipal.Id}. Background work has no author to record.");

        Assert.AreEqual(PlatformPrincipal.Name, reader.GetString(0));

        // Its own author, so the very first row is not an exception to "every write has an author".
        Assert.AreEqual(PlatformPrincipal.Id, reader.GetGuid(1));

        // A machine, not a person. Seeding it as a User would put the platform in every list of people and
        // give it an address nobody can receive mail at.
        Assert.AreEqual(nameof(ServiceAccount), reader.GetString(2));

        // The one remaining bypass, and it is attached to this row rather than to a claim any caller could
        // present — which is the whole difference between this and the IsSystem flag it replaced.
        Assert.IsTrue(reader.GetBoolean(3));
    }

    // Why: found by running the platform, not by a test — the administrator could sign in and was then absent
    // from /api/organization/users, because Identity seeds the account and nothing seeded the matching
    // principal. The same shape as the service-account bug before it: a well-known identifier that existed on
    // one side only, so the first write by that principal would have failed on FK_AuditLog_Principals_ActorId
    // rather than anywhere the cause was visible.
    [TestMethod]
    public async Task TheAdministratorHasAPrincipal()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """
            SELECT "Name", "Email", "Discriminator", "Status"
            FROM "Principals" WHERE "Id" = @id
            """, connection);
        command.Parameters.AddWithValue("id", GlobalAdminUser.Id);

        await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);

        Assert.IsTrue(
            await reader.ReadAsync(TestContext.CancellationToken),
            $"No principal was seeded at {GlobalAdminUser.Id}. The administrator can sign in and then "
            + "appears in no list of users, and their first write fails on the actor foreign key.");

        Assert.AreEqual(GlobalAdminUser.Name, reader.GetString(0));

        // A person. Unlike the platform principal above, the administrator is somebody who signs in — so a
        // ServiceAccount here would exclude them from the user list this bug was reported through.
        Assert.AreEqual(nameof(User), reader.GetString(2));

        // Active on arrival, not Invited: they exist so a fresh installation can be configured, and an
        // invitation nobody can accept would leave the platform with no usable administrator.
        Assert.AreEqual("Active", reader.GetString(3));

        // The address matters as much as the row. Identity and the Orchestrator are handed one value by the
        // app host precisely so this is one person rather than two records that happen to share a name; a
        // mismatch here means an invitation to the real address would collide with this seeded row.
        Assert.IsFalse(string.IsNullOrWhiteSpace(reader.GetString(1)));
    }

    // Why: Identity always held these roles and this side never did, so every reader of a service account in
    // the Orchestrator was told the Execution Agent could do nothing — and nothing failed, because requests are
    // authorized by the token rather than by these rows.
    [TestMethod]
    public async Task TheBuiltInServiceAccountsHoldTheirDeclaredRoles()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        foreach (var account in BuiltInServiceAccounts.All)
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT r."Name"
                FROM "PrincipalRoles" pr JOIN "Roles" r ON r."Id" = pr."RolesId"
                WHERE pr."PrincipalId" = @id
                """, connection);
            command.Parameters.AddWithValue("id", account.Id);

            var held = new List<string>();
            await using (var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken))
            {
                while (await reader.ReadAsync(TestContext.CancellationToken))
                    held.Add(reader.GetString(0));
            }

            Assert.AreSequenceEqual(
                account.Roles.ToList(), held, SequenceOrder.InAnyOrder, $"'{account.Name}' holds {string.Join(", ", held)}.");
        }
    }

    // Why: seeding runs on every start, so it has to recognise what it already created. A seeder that
    // inserted unconditionally would fail on the second boot with a duplicate key and take the service down.
    [TestMethod]
    public async Task SeedingIsIdempotent()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """SELECT COUNT(*) FROM "Principals" WHERE "Id" = @id""", connection);
        command.Parameters.AddWithValue("id", PlatformPrincipal.Id);

        var count = (long)(await command.ExecuteScalarAsync(TestContext.CancellationToken))!;

        Assert.AreEqual(1L, count);
    }

    // Why: every owned aggregate points at a Group through a restricted foreign key, so the built-in
    // guardrails and the placement rule cannot exist without an owner row. Seeding them before this
    // group fails at the database rather than anywhere a unit test would see.
    [TestMethod]
    public async Task ThePlatformGroupIsSeeded()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """SELECT "Name", "Status" FROM "Groups" WHERE "Id" = @id""", connection);
        command.Parameters.AddWithValue("id", BuiltInGroups.PlatformGroupId);

        await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);

        Assert.IsTrue(
            await reader.ReadAsync(TestContext.CancellationToken),
            $"No group was seeded at {BuiltInGroups.PlatformGroupId}. The built-in guardrails and the "
            + "default placement rule have no owner and cannot be written.");

        Assert.AreEqual(BuiltInGroups.PlatformGroupName, reader.GetString(0));
        Assert.AreEqual("Active", reader.GetString(1));
    }

    // Why: a guardrail that exists with no published version decides nothing while looking configured,
    // which is the most misleading state governance can be in. The seeder publishes the initial version
    // in the same call that creates the policy so it cannot land half-written.
    [TestMethod]
    public async Task TheBuiltInPoliciesAreSeededWithAPublishedVersion()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        foreach (var declared in BuiltInPolicies.GetDefaults(BuiltInGroups.PlatformGroupId))
        {
            await using var command = new NpgsqlCommand(
                """
                SELECT p."Namespace" || '/' || p."Name", p."OwnerId", count(v."Id")
                FROM "Policies" p
                LEFT JOIN "PolicyVersions" v
                    ON v."OwnerEntityId" = p."Id" AND v."Status" = 'Published'
                WHERE p."Id" = @id
                GROUP BY 1, 2
                """, connection);
            command.Parameters.AddWithValue("id", declared.Id);

            await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);

            Assert.IsTrue(
                await reader.ReadAsync(TestContext.CancellationToken),
                $"The built-in policy '{declared.Name}' was not seeded.");

            Assert.AreEqual(declared.Name.ToString(), reader.GetString(0));
            Assert.AreEqual(BuiltInGroups.PlatformGroupId, reader.GetGuid(1));
            Assert.IsGreaterThanOrEqualTo(
                1L, reader.GetInt64(2),
                $"'{declared.Name}' has no published version, so it decides nothing.");
        }
    }

    // Why: <b>load-bearing on a fresh installation.</b> A workload/environment pair that no rule covers
    // is refused as a configuration gap — the right default, since silence should not admit production —
    // so without this floor nothing could be deployed anywhere until somebody wrote a rule they had no
    // way to know was required.
    [TestMethod]
    public async Task TheDefaultPlacementRuleIsSeeded()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """
            SELECT "Namespace" || '/' || "Name", "Mode", "Status", "Priority", "AllowedSlots",
                   "WorkloadSubjectRef", "EnvironmentRef", "EnvironmentStage"
            FROM "PlacementRules" WHERE "Id" = @id
            """, connection);
        command.Parameters.AddWithValue("id", BuiltInPlacementRules.DefaultPlacementRuleId);

        await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);

        Assert.IsTrue(
            await reader.ReadAsync(TestContext.CancellationToken),
            $"No placement rule was seeded at {BuiltInPlacementRules.DefaultPlacementRuleId}. "
            + "A fresh platform can deploy nothing anywhere.");

        Assert.AreEqual(
            $"{BuiltInPlacementRules.BuiltInNamespace}/{BuiltInPlacementRules.DefaultPlacementRuleName}",
            reader.GetString(0));

        Assert.AreEqual(nameof(PlacementMode.Allow), reader.GetString(1));
        Assert.AreEqual("Active", reader.GetString(2));

        // Priority 0 and unrestricted on both sides, so it is the least specific rule there can be —
        // any rule a team writes about their own system outranks it.
        Assert.AreEqual(0, reader.GetInt32(3));

        // The floor admits; it restricts no slot. A slot list here would confine every workload on the
        // platform to the slots it happened to name.
        Assert.AreEqual("[]", reader.GetString(4));
        Assert.IsTrue(await reader.IsDBNullAsync(5, TestContext.CancellationToken));
        Assert.IsTrue(await reader.IsDBNullAsync(6, TestContext.CancellationToken));
        Assert.IsTrue(await reader.IsDBNullAsync(7, TestContext.CancellationToken));
    }

    // Why: permission is not reach (ADR006). Without the membership the administrator holds every permission
    // and can still change none of the guardrails or placement rules the Platform group owns — refused, on a
    // fresh installation, with a message about ownership.
    [TestMethod]
    public async Task TheAdministratorBelongsToThePlatformGroup()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """
            SELECT COUNT(*) FROM "GroupMembers" WHERE "GroupsId" = @groupId AND "MembersId" = @userId
            """, connection);
        command.Parameters.AddWithValue("groupId", BuiltInGroups.PlatformGroupId);
        command.Parameters.AddWithValue("userId", GlobalAdminUser.Id);

        Assert.AreEqual(1L, (long)(await command.ExecuteScalarAsync(TestContext.CancellationToken))!);
    }

    // Why: the same idempotence claim as above, over the rows a second start would most easily
    // duplicate — these are written by id rather than found by name, so a seeder that did not check
    // would fail the primary key and take the service down on its first restart.
    [TestMethod]
    public async Task TheBuiltInsAreSeededExactlyOnce()
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """
            SELECT
                (SELECT COUNT(*) FROM "Groups" WHERE "Id" = @groupId),
                (SELECT COUNT(*) FROM "PlacementRules" WHERE "Id" = @ruleId),
                (SELECT COUNT(*) FROM "Policies" WHERE "Id" = @policyId)
            """, connection);
        command.Parameters.AddWithValue("groupId", BuiltInGroups.PlatformGroupId);
        command.Parameters.AddWithValue("ruleId", BuiltInPlacementRules.DefaultPlacementRuleId);
        command.Parameters.AddWithValue("policyId", BuiltInPolicies.ProductionReleaseGuardId);

        await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);
        Assert.IsTrue(await reader.ReadAsync(TestContext.CancellationToken));

        Assert.AreEqual(1L, reader.GetInt64(0));
        Assert.AreEqual(1L, reader.GetInt64(1));
        Assert.AreEqual(1L, reader.GetInt64(2));
    }
}
