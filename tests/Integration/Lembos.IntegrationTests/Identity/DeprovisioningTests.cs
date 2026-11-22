using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// What archiving an account actually takes away.
/// </summary>
/// <remarks>
/// Archiving used to be a status column and nothing else. The status was consulted at the login form and at
/// the password grant — the two places somebody starts a <em>new</em> session — and nowhere that a session
/// already open is resumed or evaluated. So the directory sync retired a leaver, reported success, and the
/// leaver's Portal kept working: the refresh token still redeemed, and introspection still reported the full
/// permission set, because the Orchestrator asks the issuer what a principal may do and the issuer answered
/// from roles it had not been told to stop honouring.
/// <para>
/// These are the two halves of the answer. <c>ArchivedAccountTests</c> in the fast suite covers the sign-in
/// guard itself; what needs a running issuer is whether a real token, minted by real OpenIddict, stops being
/// worth anything.
/// </para>
/// </remarks>
[TestClass]
public class DeprovisioningTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string Secret = "integration-tests-only";
    private const string SynchronizerClientId = "directory-synchronizer";
    private const string ReconcilerClientId = "drift-reconciler";

    private async Task<string> MachineTokenAsync(string clientId)
    {
        var response = await LembosApp.MachineTokenAsync(clientId, TestContext.CancellationToken);

        Assert.IsTrue(response.Issued, response.Body);

        return response.AccessToken!;
    }

    private async Task<JsonElement> IntrospectAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/connect/introspect")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token })
        };

        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"orchestrator:{Secret}")));

        var response = await LembosApp.Client.SendAsync(request, TestContext.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static HashSet<string> PermissionsOf(JsonElement document) =>
        document.TryGetProperty("permission", out var permission)
            ? permission.ValueKind is JsonValueKind.Array
                ? [.. permission.EnumerateArray().Select(value => value.GetString()!)]
                : [permission.GetString()!]
            : [];

    private async Task<Guid> ProvisionAsync(string externalId, string email)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/accounts")
        {
            Content = JsonContent.Create(new
            {
                Provider = "GitHub",
                ExternalId = externalId,
                Email = email,
                DisplayName = "Departing Colleague"
            })
        };

        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", await MachineTokenAsync(SynchronizerClientId));

        var response = await LembosApp.IdentityInternalListenerClient.SendAsync(request, TestContext.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);

        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<HttpResponseMessage> ArchiveAsync(Guid id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/admin/accounts/{id}/archive");

        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", await MachineTokenAsync(SynchronizerClientId));

        return await LembosApp.IdentityInternalListenerClient.SendAsync(request, TestContext.CancellationToken);
    }

    private async Task<int> StatusOfAsync(Guid id)
    {
        await using var connection = new NpgsqlConnection(LembosApp.IdentityConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """SELECT "Status" FROM "AspNetUsers" WHERE "Id" = @id""", connection);

        command.Parameters.AddWithValue("id", id);

        return (int)(await command.ExecuteScalarAsync(TestContext.CancellationToken))!;
    }

    private async Task SetStatusAsync(string clientId, int status)
    {
        await using var connection = new NpgsqlConnection(LembosApp.IdentityConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """UPDATE "AspNetUsers" SET "Status" = @status WHERE "ClientId" = @clientId""", connection);

        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("clientId", clientId);

        Assert.AreEqual(1, await command.ExecuteNonQueryAsync(TestContext.CancellationToken),
            $"No service account is registered against '{clientId}'.");
    }

    // Why: the endpoint's own contract. It used to discard the IdentityResult from UpdateAsync and answer 204
    // regardless, so a concurrency-slot clash reported a retirement that had not happened — and a leaver the
    // sync believes it has already archived is one it will never try again.
    [TestMethod]
    public async Task ArchivingAnAccountDisablesIt()
    {
        // A fresh external id per run. The app host keeps Postgres on a persistent container lifetime, so the
        // database outlives the fixture — and provisioning is idempotent by external id, so a fixed one would
        // find the account the *previous* run archived and this test would assert against its own history.
        var externalId = $"leaver-{Guid.NewGuid():N}";

        var id = await ProvisionAsync(externalId, $"{externalId}@example.com");

        Assert.AreEqual(1, await StatusOfAsync(id), "A freshly provisioned account should be Active.");

        var response = await ArchiveAsync(id);
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode, body);
        Assert.AreEqual(2, await StatusOfAsync(id), "The archived account was not left Disabled.");
    }

    // Why: THE test for the introspection half. The Orchestrator validates by introspection precisely so that
    // authority can be withdrawn without waiting for a token to expire — but the enricher re-derived the
    // subject's permissions from their roles and never asked whether the account was still active, so an
    // archived principal introspected as fully authorized until the token ran out on its own.
    //
    // A service account is the subject here because it is the one principal this fixture can obtain a real
    // token for without driving a browser. The enricher makes no distinction: it looks up the subject and
    // reads its status, whether that subject is a person or a machine.
    [TestMethod]
    public async Task AnArchivedSubjectsLiveTokenCarriesNoPermissions()
    {
        var token = await MachineTokenAsync(ReconcilerClientId);

        // The token is worth something to begin with, or the assertion below proves nothing.
        Assert.IsNotEmpty(PermissionsOf(await IntrospectAsync(token)),
            "The reconciler's token carried no permissions even before the account was disabled.");

        try
        {
            await SetStatusAsync(ReconcilerClientId, 2);

            var introspection = await IntrospectAsync(token);

            Assert.IsEmpty(PermissionsOf(introspection),
                "A disabled subject's token still introspected as carrying permissions.");

            Assert.IsFalse(introspection.TryGetProperty("admin", out _),
                "A disabled subject's token still carried the admin claim.");
        }
        finally
        {
            // Restored whatever the assertions did. The fixture is shared by the whole assembly and the
            // deployed worker authenticates as this account, so leaving it disabled would fail unrelated
            // tests in a way that pointed nowhere near this one.
            await SetStatusAsync(ReconcilerClientId, 1);
        }
    }
}
