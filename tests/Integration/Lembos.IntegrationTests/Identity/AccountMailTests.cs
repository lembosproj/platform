using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lembos.Core.Authorization;
using Npgsql;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// Account email, owed by Identity and sent by the Worker's Notifier through the relay — and the surface it is read on.
/// </summary>
/// <remarks>
/// Against the deployed set because every hop is a different process: the Orchestrator invites, the Worker has Identity
/// owe the invitation, Identity's dispatcher starts the Notifier's workflow, and the Notifier reads it back and sends it
/// through MailPit.
/// </remarks>
[TestClass]
public class AccountMailTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: Identity holds no relay any more. If the Notifier could not read what it owes — no permission, no route, a
    // trigger nothing serves — nobody invited would ever hear of it, and nothing would fail anywhere.
    [TestMethod]
    public async Task AnInvitation_ReachesThePerson_ThroughTheWorker_AndIsForgottenOnceSent()
    {
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);
        var email = $"invited-{Guid.CreateVersion7():N}@example.test";

        var invited = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($name: String!, $email: String!) { inviteUser(input: { name: $name, email: $email }) { user { id } errors { __typename ... on Error { message } } } }",
            new { name = "Invited Person", email },
            TestContext.CancellationToken);
        PlatformCalls.AssertMade(invited);

        var (subject, text) = await MessageToAsync(email);

        Assert.AreEqual("You're invited to Lembos", subject);
        Assert.Contains("/account/accept-invite", text);
        Assert.AreEqual(0L, await StillOwedToAsync(email), "Identity still holds the invitation's link after it was sent.");
    }

    // Why: archiving an invited person closes their account without restamping it, so the link they were sent still
    // verifies. Accepting it confirmed their address and set a password on the closed account — one a later restore would
    // have opened with it.
    [TestMethod]
    public async Task AnArchivedPersonsInvitation_IsRefused()
    {
        var token = await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken);
        var email = $"invited-{Guid.CreateVersion7():N}@example.test";

        var invited = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($name: String!, $email: String!) { inviteUser(input: { name: $name, email: $email }) { user { id } errors { __typename ... on Error { message } } } }",
            new { name = "Archived Invitee", email },
            TestContext.CancellationToken);
        PlatformCalls.AssertMade(invited);
        var id = invited.GetProperty("data").GetProperty("inviteUser").GetProperty("user").GetProperty("id").GetGuid();

        var (_, text) = await MessageToAsync(email);
        var link = Regex.Match(text, @"/account/accept-invite\?[^\s""<>)]+").Value;
        Assert.IsFalse(string.IsNullOrEmpty(link), text);

        var archived = await PlatformCalls.GraphQlAsync(
            token,
            "mutation ($id: UUID!) { archiveUser(input: { id: $id }) { user { id } errors { __typename ... on Error { message } } } }",
            new { id },
            TestContext.CancellationToken);
        PlatformCalls.AssertMade(archived);
        await ClosedAsync(id);

        // When
        var page = await LembosApp.Client.GetStringAsync(WebUtility.HtmlDecode(link), TestContext.CancellationToken);

        // Then
        Assert.Contains("This invitation is no longer valid.", page);
        Assert.DoesNotContain("Activate Account", page);
    }

    /// <summary>Waits for the deployed Worker to carry the archive across and close the account.</summary>
    private async Task ClosedAsync(Guid id)
    {
        const int disabled = 2;

        await using var connection = new NpgsqlConnection(LembosApp.IdentityConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);

        while (DateTimeOffset.UtcNow < deadline)
        {
            await using var command = new NpgsqlCommand("""SELECT "Status" FROM "AspNetUsers" WHERE "Id" = @id""", connection);
            command.Parameters.AddWithValue("id", id);

            if (await command.ExecuteScalarAsync(TestContext.CancellationToken) is disabled)
                return;

            await Task.Delay(500, TestContext.CancellationToken);
        }

        Assert.Fail($"Account {id} was not closed within two minutes of being archived.");
    }

    // Why: each message carries a link that opens the account it names. The provisioner holds every other admin route,
    // and must not be able to read these.
    [TestMethod]
    public async Task OnlyTheNotifier_ReadsWhatIsOwed()
    {
        var notifier = await LembosApp.MachineTokenAsync(BuiltInServiceAccounts.Notifier.ClientId, TestContext.CancellationToken);
        var synchronizer = await LembosApp.MachineTokenAsync(
            BuiltInServiceAccounts.DirectorySynchronizer.ClientId, TestContext.CancellationToken);
        Assert.IsTrue(notifier.Issued, notifier.Body);
        Assert.IsTrue(synchronizer.Issued, synchronizer.Body);

        Assert.AreEqual(HttpStatusCode.NotFound, await ReadAsync(notifier.AccessToken!));
        Assert.AreEqual(HttpStatusCode.Forbidden, await ReadAsync(synchronizer.AccessToken!));
    }

    private async Task<HttpStatusCode> ReadAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/admin/mail/{Guid.CreateVersion7()}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await LembosApp.IdentityInternalListenerClient.SendAsync(request, TestContext.CancellationToken);
        return response.StatusCode;
    }

    /// <summary>The message MailPit holds for <paramref name="address"/>, waiting for it to arrive.</summary>
    private async Task<(string Subject, string Text)> MessageToAsync(string address)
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

                return (message.GetProperty("Subject").GetString()!, message.GetProperty("Text").GetString() ?? string.Empty);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), TestContext.CancellationToken);
        }

        throw new AssertFailedException($"Nothing reached {address} within two minutes.");
    }

    /// <summary>How many messages Identity still owes <paramref name="address"/>, once the send has had a moment to say so.</summary>
    private async Task<long> StillOwedToAsync(string address)
    {
        await using var connection = new NpgsqlConnection(LembosApp.IdentityConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        for (var attempt = 0; ; attempt++)
        {
            await using var command = new NpgsqlCommand("""SELECT count(*) FROM "OutgoingMail" WHERE "To" = @to""", connection);
            command.Parameters.AddWithValue("to", address);

            var owed = (long)(await command.ExecuteScalarAsync(TestContext.CancellationToken))!;
            if (owed is 0 || attempt is 10)
                return owed;

            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.CancellationToken);
        }
    }
}
