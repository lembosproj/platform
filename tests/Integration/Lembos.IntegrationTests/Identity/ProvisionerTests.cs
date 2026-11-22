using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Lembos.Core.Authorization;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// What the Directory Synchronizer service account may do.
/// </summary>
/// <remarks>
/// This is the account that replaces an in-process principal which held every permission and bypassed the
/// ownership layer outright. The point of these tests is not that it works — it is that it is *bounded*,
/// because an unbounded replacement would have moved the problem rather than solved it.
/// </remarks>
[TestClass]
public class ProvisionerTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string SynchronizerClientId = "directory-synchronizer";
    private const string Secret = "integration-tests-only";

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

    private async Task<string> GetSynchronizerTokenAsync()
    {
        var response = await LembosApp.MachineTokenAsync(SynchronizerClientId, TestContext.CancellationToken);

        Assert.IsTrue(response.Issued, response.Body);

        return response.AccessToken!;
    }

    // Why: the Provisioner role is what lets the worker onboard at all. drift-reconciler was configured
    // with Contributor, which grants Organization READ ONLY — so a worker using it could not have created a
    // user, and the failure would have appeared as a 403 from a background job rather than at configuration
    // time. This pins that the synchronizer holds the permissions it actually needs — its own, internal ones, and
    // not an administrator's authority over people (ADR006).
    [TestMethod]
    public async Task TheSynchronizerCanProvisionUsers()
    {
        var permissions = PermissionsOf(await IntrospectAsync(await GetSynchronizerTokenAsync())).ToList();

        CollectionAssert.Contains(permissions, InternalPermissionNames.Directory.People);
        CollectionAssert.Contains(permissions, InternalPermissionNames.Directory.Accounts);
        CollectionAssert.DoesNotContain(permissions, PermissionNames.OrganizationUsersManage);
    }

    // Why: THE test for this stage. The in-process principal it replaces held every permission and skipped
    // the ownership layer. Granting the worker Administrator would have been the easy migration and would
    // have preserved exactly the property worth removing — so this asserts the authority is bounded, not
    // merely sufficient.
    [TestMethod]
    public async Task TheSynchronizerIsNotAnAdministrator()
    {
        var introspection = await IntrospectAsync(await GetSynchronizerTokenAsync());
        var permissions = PermissionsOf(introspection);

        Assert.IsFalse(
            introspection.TryGetProperty("admin", out _),
            "The Worker must not carry the blanket admin claim.");

        // A handful, not the closed set. The exact number will drift as the role is tuned; what must not
        // drift is that it stays far short of everything.
        Assert.IsLessThan(
            15, permissions.Count,
            $"The Worker holds {permissions.Count} permissions, which looks like an administrator.");

        // Spot-checks from modules it has no business writing to.
        Assert.DoesNotContain("automation:workflows:write", permissions);
        Assert.DoesNotContain("governance:policies:write", permissions);
        Assert.DoesNotContain("organization:roles:manage", permissions);
    }
}
