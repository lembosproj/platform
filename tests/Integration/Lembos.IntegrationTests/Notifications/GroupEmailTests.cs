using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Lembos.IntegrationTests.Notifications;

/// <summary>
/// A group's email address, connected the way a person would: the Worker mails it a code through the relay, and the
/// code entered back connects it (ADR019).
/// </summary>
/// <remarks>
/// Against the deployed set because every hop is a different process: the Orchestrator writes the trigger, the
/// dispatcher starts the Worker's workflow, the Worker signs in as the Notifier, issues the code and sends it through
/// MailPit.
/// </remarks>
[TestClass]
public partial class GroupEmailTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string CreateGroup = """
        mutation CreateGroup($input: CreateGroupInput!) {
          createGroup(input: $input) { group { id } errors { __typename ... on Error { message } } }
        }
        """;

    private const string AddGroupMember = """
        mutation AddGroupMember($input: AddGroupMemberInput!) {
          addGroupMember(input: $input) { group { id } errors { __typename ... on Error { message } } }
        }
        """;

    private const string AddEmail = """
        mutation AddEmail($input: AddGroupNotificationDestinationInput!) {
          addGroupNotificationDestination(input: $input) { notificationSettings { channels } errors { __typename ... on Error { message } } }
        }
        """;

    private const string Connect = """
        mutation Connect($input: ConnectNotificationDestinationInput!) {
          connectNotificationDestination(input: $input) { notificationSettings { channels } errors { __typename ... on Error { message } } }
        }
        """;

    // The code stands on a line of its own in the text part, so a group name with digits in it is never mistaken for it.
    [GeneratedRegex(@"^\s*(\d{6})\s*$", RegexOptions.Multiline)]
    private static partial Regex SixDigits();

    // Why: the code is the only proof a group's address answers. If the Worker could not send it — no Notifier key, no
    // relay, a trigger nothing serves — every group address would wait for ever, with nothing failing anywhere.
    [TestMethod]
    public async Task AGroupsAddress_IsMailedItsCode_AndConnectsWithIt()
    {
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);
        var address = $"team-{Guid.CreateVersion7():N}@example.test";

        var created = await PlatformCalls.GraphQlAsync(
            token, CreateGroup, new { input = new { name = $"mail-{Guid.CreateVersion7():N}"[..24] } },
            TestContext.CancellationToken);
        PlatformCalls.AssertMade(created);
        var groupId = created.GetProperty("data").GetProperty("createGroup").GetProperty("group").GetProperty("id").GetGuid();

        // A member, so the administrator reaches the group they set an address for.
        var joined = await PlatformCalls.GraphQlAsync(
            token, AddGroupMember, new { input = new { id = groupId, userId = Core.Authorization.GlobalAdminUser.Id } },
            TestContext.CancellationToken);
        PlatformCalls.AssertMade(joined);

        var added = await PlatformCalls.GraphQlAsync(
            token, AddEmail,
            new
            {
                input = new
                {
                    groupId,
                    address = new { email = new { email = address } },
                    topics = new[] { "InstanceWorkFailed" },
                    includeSubgroups = true
                }
            },
            TestContext.CancellationToken);
        PlatformCalls.AssertMade(added);
        Assert.AreEqual("Pending", await ConnectionOfAsync(address));

        var code = await CodeSentToAsync(address);

        var connected = await PlatformCalls.GraphQlAsync(
            token, Connect, new { input = new { id = await DestinationIdAsync(address), code } }, TestContext.CancellationToken);
        PlatformCalls.AssertMade(connected);
        Assert.AreEqual("Connected", await ConnectionOfAsync(address));
    }

    /// <summary>The six digits in the message MailPit holds for <paramref name="address"/>, waiting for it to arrive.</summary>
    private async Task<string> CodeSentToAsync(string address)
    {
        using var mail = new HttpClient { BaseAddress = LembosApp.MailPit };
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);

        while (DateTimeOffset.UtcNow < deadline)
        {
            var found = await mail.GetFromJsonAsync<JsonElement>(
                $"/api/v1/search?query={Uri.EscapeDataString($"to:\"{address}\"")}", TestContext.CancellationToken);

            if (found.GetProperty("messages") is { ValueKind: JsonValueKind.Array } messages && messages.GetArrayLength() > 0)
            {
                var id = messages[0].GetProperty("ID").GetString();
                var message = await mail.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}", TestContext.CancellationToken);
                var text = message.GetProperty("Text").GetString() ?? string.Empty;

                return SixDigits().Match(text) is { Success: true } match
                    ? match.Groups[1].Value
                    : throw new AssertFailedException($"The message to {address} carries no code: {text}");
            }

            await Task.Delay(TimeSpan.FromSeconds(1), TestContext.CancellationToken);
        }

        throw new AssertFailedException($"No code reached {address} within two minutes.");
    }

    // The address is stored as its type's record, in JSON: a group's email is its "email" member.
    private async Task<Guid> DestinationIdAsync(string address) =>
        (Guid)(await ScalarAsync("""SELECT "Id" FROM "NotificationDestinations" WHERE "Address"::jsonb ->> 'email' = @address""", address))!;

    private async Task<string?> ConnectionOfAsync(string address) =>
        (string?)await ScalarAsync(
            """SELECT "Connection" FROM "NotificationDestinations" WHERE "Address"::jsonb ->> 'email' = @address""", address);

    private async Task<object?> ScalarAsync(string sql, string address)
    {
        await using var connection = new NpgsqlConnection(LembosApp.OrchestratorConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("address", address);

        return await command.ExecuteScalarAsync(TestContext.CancellationToken);
    }
}
