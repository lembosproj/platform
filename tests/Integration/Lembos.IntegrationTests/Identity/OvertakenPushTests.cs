using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Lembos.Core.Authorization;
using Npgsql;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// A push read at an older concurrency token of a person than the account has taken changes nothing, on the running Identity
/// Server's own routes (ADR007).
/// </summary>
/// <remarks>
/// The guard itself is in the Identity tests; this is the token arriving as the Worker sends it, on the internal
/// listener, as the account it is compared on is stored.
/// </remarks>
[TestClass]
public class OvertakenPushTests
{
    public TestContext TestContext { get; set; } = null!;

    private const int Active = 1;
    private const int Disabled = 2;

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        var token = await LembosApp.MachineTokenAsync(
            BuiltInServiceAccounts.DirectorySynchronizer.ClientId, TestContext.CancellationToken);

        Assert.IsTrue(token.Issued, token.Body);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        return await LembosApp.IdentityInternalListenerClient.SendAsync(request, TestContext.CancellationToken);
    }

    private async Task<Guid> ProvisionAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/accounts")
        {
            Content = JsonContent.Create(new
            {
                Provider = "GitHub",
                ExternalId = $"overtaken-{Guid.NewGuid():N}",
                Email = $"overtaken-{Guid.NewGuid():N}@lembos.test",
                DisplayName = "Overtaken Push"
            })
        };

        using var response = await SendAsync(request);
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    private async Task PushStatusAsync(Guid id, string route, long concurrencyToken)
    {
        using var response = await SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/admin/accounts/{id}/{route}?concurrencyToken={concurrencyToken}"));

        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.CancellationToken));
    }

    private async Task<(int Status, long? ConcurrencyToken)> AccountAsync(Guid id)
    {
        await using var connection = new NpgsqlConnection(LembosApp.IdentityConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = new NpgsqlCommand(
            """SELECT "Status", "SyncedConcurrencyToken" FROM "AspNetUsers" WHERE "Id" = @id""", connection);
        command.Parameters.AddWithValue("id", id);

        await using var reader = await command.ExecuteReaderAsync(TestContext.CancellationToken);
        Assert.IsTrue(await reader.ReadAsync(TestContext.CancellationToken), $"No account {id}.");

        return (reader.GetInt32(0), await reader.IsDBNullAsync(1, TestContext.CancellationToken) ? null : reader.GetInt64(1));
    }

    // Why: the leaver who could sign in again. A sync that read them before they left pushed "restore" after the archive,
    // and the account stayed open — the token has to survive the trip from the Worker to be compared at all.
    [TestMethod]
    public async Task ARestoreReadBeforeTheArchive_LeavesTheAccountArchived()
    {
        // Given
        var id = await ProvisionAsync();
        await PushStatusAsync(id, "archive", concurrencyToken: 6);

        // When
        await PushStatusAsync(id, "restore", concurrencyToken: 5);

        // Then
        Assert.AreEqual((Disabled, 6L), await AccountAsync(id));
    }

    [TestMethod]
    public async Task ARestoreReadAfterTheArchive_ReopensTheAccount()
    {
        // Given
        var id = await ProvisionAsync();
        await PushStatusAsync(id, "archive", concurrencyToken: 6);

        // When
        await PushStatusAsync(id, "restore", concurrencyToken: 7);

        // Then
        Assert.AreEqual((Active, 7L), await AccountAsync(id));
    }
}
