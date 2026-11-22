using System.Net;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>A Microsoft Entra ID group read as the directory through Graph, against a controlled API.</summary>
[TestClass]
public class EntraDirectoryTests
{
    private const string Group = "11111111-1111-1111-1111-111111111111";

    public TestContext TestContext { get; set; } = null!;

    // The Graph token is the broker's to obtain now; the source is handed one.
    private static DirectoryApi WithToken() => new();

    private static EntraDirectorySource Source(
        DirectoryApi api,
        Dictionary<string, string>? bindings = null,
        DirectoryAttributesConfig? attributes = null) =>
        new(api.Client("https://graph.microsoft.com/v1.0/"),
            new EntraDirectoryConfig
            {
                Enabled = true,
                Group = Group
            },
            new IssuedDirectoryTokens(),
            new DirectoryRoleBindingsConfig(bindings ?? []),
            attributes ?? new DirectoryAttributesConfig(),
            NullLogger<EntraDirectorySource>.Instance);

    private static string User(string id, string? mail = null, string upn = "person@contoso.example", bool enabled = true, string? name = null) =>
        $$"""{"id": "{{id}}", "mail": {{(mail is null ? "null" : $"\"{mail}\"")}}, "userPrincipalName": "{{upn}}", "accountEnabled": {{(enabled ? "true" : "false")}}, "displayName": {{(name is null ? "null" : $"\"{name}\"")}}}""";

    // Why: a nested team is how an organisation arranges itself, and Graph pages by @odata.nextLink. Reading only the
    // first page, or only direct members, would archive everyone else.
    [TestMethod]
    public async Task EveryPageOfTransitiveMembersIsRead_AsTheAppRegistration()
    {
        var api = WithToken()
            .On("$skiptoken=2", () => DirectoryApi.Json($$"""{"value": [{{User("c")}}]}"""))
            .On($"groups/{Group}/transitiveMembers/microsoft.graph.user", () => DirectoryApi.Json(
                $$"""{"value": [{{User("a")}}, {{User("b")}}], "@odata.nextLink": "https://graph.microsoft.com/v1.0/groups/{{Group}}/transitiveMembers/microsoft.graph.user?$skiptoken=2"}"""));

        var members = await Source(api).ListMembersAsync(TestContext.CancellationToken);

        Assert.AreSequenceEqual(["a", "b", "c"], members.Select(member => member.ExternalId).Order().ToList());

        var read = api.Requests[0];
        Assert.AreEqual($"Bearer {IssuedDirectoryTokens.For(null)}", read.Headers.Authorization!.ToString());
        Assert.AreEqual("eventual", read.Headers.GetValues("ConsistencyLevel").Single());
    }

    // Why: disabling the account is how a person leaves an Entra tenant; one still listed in the group but disabled
    // must read as a leaver, or they would keep their platform account.
    [TestMethod]
    public async Task ADisabledAccount_IsNotAMember()
    {
        var api = WithToken().On("transitiveMembers", () => DirectoryApi.Json(
            $$"""{"value": [{{User("a")}}, {{User("b", enabled: false)}}]}"""));

        var members = await Source(api).ListMembersAsync(TestContext.CancellationToken);

        Assert.AreSequenceEqual(["a"], members.Select(member => member.ExternalId).ToList());
    }

    // Why: most people in a tenant have a mailbox, and those who do not still sign in with a principal name that is
    // usually an address; a member with neither would otherwise be provisioned with no address at all.
    [TestMethod]
    public async Task TheAddressIsTheMailbox_OrElseThePrincipalName()
    {
        var api = WithToken().On("transitiveMembers", () => DirectoryApi.Json(
            $$"""{"value": [{{User("a", mail: "ada@contoso.example", name: "Ada")}}, {{User("b", upn: "bob@contoso.onmicrosoft.com")}}]}"""));

        var members = (await Source(api).ListMembersAsync(TestContext.CancellationToken)).ToDictionary(member => member.ExternalId);

        Assert.AreEqual("ada@contoso.example", members["a"].Email);
        Assert.AreEqual("Ada", members["a"].DisplayName);
        Assert.AreEqual("bob@contoso.onmicrosoft.com", members["b"].Email);
    }

    // Why: Graph returns only the fields $select asks for, so a rewritten attribute that was not asked for would never
    // arrive and every member would quietly fall back.
    [TestMethod]
    public async Task ARewrittenAttribute_IsAskedForAndRead()
    {
        var api = WithToken().On("transitiveMembers", () => DirectoryApi.Json(
            """{"value": [{"id": "a", "userPrincipalName": "ada@contoso.example", "accountEnabled": true, "onPremisesSamAccountName": "ada"}]}"""));

        var members = await Source(api, attributes: new DirectoryAttributesConfig { Name = ["onPremisesSamAccountName"] })
            .ListMembersAsync(TestContext.CancellationToken);

        Assert.AreEqual("ada", members.Single().DisplayName);
        Assert.Contains("onPremisesSamAccountName", Uri.UnescapeDataString(api.Requests[0].RequestUri!.Query));
    }

    // Why: a bound group confers its role by object id, nested members included, the same way the roster is read.
    [TestMethod]
    public async Task ABoundGroupConfersItsRole()
    {
        const string admins = "22222222-2222-2222-2222-222222222222";
        var api = WithToken()
            .On($"groups/{admins}/", () => DirectoryApi.Json($$"""{"value": [{{User("a")}}]}"""))
            .On($"groups/{Group}/", () => DirectoryApi.Json($$"""{"value": [{{User("a")}}, {{User("b")}}]}"""));

        var members = (await Source(api, new Dictionary<string, string> { [admins] = "Administrator" }).ListMembersAsync(TestContext.CancellationToken))
            .ToDictionary(member => member.ExternalId);

        Assert.AreSequenceEqual(["Administrator"], members["a"].ConferredRoles);
        Assert.IsEmpty(members["b"].ConferredRoles);
    }

    // Why: a refused token is the whole tenant unreadable, not empty; and Graph's throttling is the one failure worth
    // waiting out.
    [TestMethod]
    public async Task ARefusedToken_Fails_AndThrottling_AsksToRetry()
    {
        var refused = new DirectoryApi().On(_ => true, _ => DirectoryApi.Status(HttpStatusCode.Unauthorized));
        var unauthorized = await Assert.ThrowsExactlyAsync<DirectoryRefusedException>(
            () => Source(refused).ListMembersAsync(TestContext.CancellationToken));
        Assert.IsTrue(unauthorized.IsCredential);

        var throttled = WithToken().On("transitiveMembers", () => DirectoryApi.Status(HttpStatusCode.TooManyRequests, ("Retry-After", "12")));
        var limited = await Assert.ThrowsExactlyAsync<DirectoryRateLimitedException>(
            () => Source(throttled).ListMembersAsync(TestContext.CancellationToken));

        Assert.AreEqual(TimeSpan.FromSeconds(12), limited.RetryAfter);
    }
}
