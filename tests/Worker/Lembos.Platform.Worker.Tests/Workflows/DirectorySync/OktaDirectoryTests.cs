using System.Net;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>An Okta group read as the directory, against a controlled API.</summary>
[TestClass]
public class OktaDirectoryTests
{
    public TestContext TestContext { get; set; } = null!;

    private static OktaDirectorySource Source(
        DirectoryApi api,
        Dictionary<string, string>? bindings = null,
        DirectoryAttributesConfig? attributes = null) =>
        new(api.Client(),
            new OktaDirectoryConfig
            {
                Enabled = true,
                // An authorization server, as a sign-in entry often names: the API is still the org's.
                Url = new Uri("https://acme.okta.com/oauth2/default"),
                Group = "Engineering"
            },
            new IssuedDirectoryTokens(),
            new DirectoryRoleBindingsConfig(bindings ?? []),
            attributes ?? new DirectoryAttributesConfig(),
            NullLogger<OktaDirectorySource>.Instance);

    /// <summary>
    /// Okta asked for a group by name, as every read asks first, answering with the group whose id is its name after
    /// <c>00g</c> — or with what <paramref name="named"/> says for a name it knows.
    /// </summary>
    private static DirectoryApi Okta(Func<string, string?>? named = null) => new DirectoryApi().On(
        request => request.RequestUri!.Query.Contains("search=", StringComparison.Ordinal),
        request =>
        {
            var name = Uri.UnescapeDataString(request.RequestUri!.Query).Split('"')[1];
            return DirectoryApi.Json(named?.Invoke(name) ?? $$$"""[{"id": "00g{{{name}}}", "profile": {"name": "{{{name}}}"}}]""");
        });

    private static string User(string id, string status = "ACTIVE", string profile = """{"email": "person@acme.example", "login": "person@acme.example"}""") =>
        $$"""{"id": "{{id}}", "status": "{{status}}", "profile": {{profile}}}""";

    // Why: Okta pages by a Link header to follow as given; stopping at the first page would archive everyone after it.
    [TestMethod]
    public async Task EveryPageIsRead_ByTheLinkHeader_FromTheOrgsApi()
    {
        var api = Okta()
            .On("after=00u2", () => DirectoryApi.Json($"[{User("00u3")}]"))
            .On("groups/00gEngineering/users", () => DirectoryApi.Json($"[{User("00u1")},{User("00u2")}]",
                ("Link", """<https://acme.okta.com/api/v1/groups/00gEngineering/users?limit=200>; rel="self", <https://acme.okta.com/api/v1/groups/00gEngineering/users?after=00u2&limit=200>; rel="next" """)));

        var members = await Source(api).ListMembersAsync(TestContext.CancellationToken);

        Assert.AreSequenceEqual(["00u1", "00u2", "00u3"], members.Select(member => member.ExternalId).Order().ToList());
        Assert.AreEqual(
            """https://acme.okta.com/api/v1/groups?search=profile.name%20eq%20%22Engineering%22""",
            api.Requests[0].RequestUri!.AbsoluteUri);
        Assert.AreEqual("https://acme.okta.com/api/v1/groups/00gEngineering/users?limit=200", api.Requests[1].RequestUri!.AbsoluteUri);
        Assert.AreEqual($"SSWS {IssuedDirectoryTokens.For(null)}", api.Requests[1].Headers.Authorization!.ToString());
    }

    // Why: suspending and deprovisioning are how a person leaves Okta, and a staged user has not joined yet. Listing
    // any of them would keep, or hand out, an account to someone who is not working here.
    [TestMethod]
    public async Task OnlyPeopleStillHere_AreMembers()
    {
        var api = Okta().On("users", () => DirectoryApi.Json(
            $"[{User("a")},{User("b", "SUSPENDED")},{User("c", "DEPROVISIONED")},{User("d", "STAGED")},{User("e", "LOCKED_OUT")},{User("f", "PASSWORD_EXPIRED")}]"));

        var members = await Source(api).ListMembersAsync(TestContext.CancellationToken);

        Assert.AreSequenceEqual(["a", "e", "f"], members.Select(member => member.ExternalId).Order().ToList());
    }

    // Why: Okta's profile is where a person is described, and most profiles carry a first and last name rather than a
    // display name — a list showing a login instead would be the worse of what Okta knows.
    [TestMethod]
    public async Task APersonIsNamedAndAddressedFromTheirProfile()
    {
        var api = Okta().On("users", () => DirectoryApi.Json($$"""
            [{{User("a", profile: """{"email": "ada@acme.example", "login": "ada", "displayName": "Ada L."}""")}},
             {{User("b", profile: """{"email": "bob@acme.example", "login": "bob", "firstName": "Bob", "lastName": "Ray"}""")}}]
            """));

        var members = (await Source(api).ListMembersAsync(TestContext.CancellationToken)).ToDictionary(member => member.ExternalId);

        Assert.AreEqual("Ada L.", members["a"].DisplayName);
        Assert.AreEqual("ada@acme.example", members["a"].Email);
        Assert.AreEqual("Bob Ray", members["b"].DisplayName);
        Assert.AreEqual("https://acme.okta.com/admin/user/profile/view/b", members["b"].ProfileUrl);
    }

    // Why: rewriting a field is one dotted path into Okta's record, and it replaces Okta's own choice.
    [TestMethod]
    public async Task ARewrittenAttribute_ReadsADottedPath()
    {
        var api = Okta().On("users", () => DirectoryApi.Json($$"""
            [{{User("a", profile: """{"email": "ada@acme.example", "login": "ada", "secondEmail": "ada@home.example"}""")}}]
            """));

        var members = await Source(api, attributes: new DirectoryAttributesConfig { Email = ["profile.secondEmail"] })
            .ListMembersAsync(TestContext.CancellationToken);

        Assert.AreEqual("ada@home.example", members.Single().Email);
    }

    // Why: a bound group confers its role, named as the roster's is; Okta's throttling is the failure worth waiting out, for as long as
    // its reset header says.
    [TestMethod]
    public async Task ABoundGroupConfersItsRole_AndThrottlingAsksToRetry()
    {
        var api = Okta()
            .On("groups/00gAdmins/users", () => DirectoryApi.Json($"[{User("a")}]"))
            .On("groups/00gEngineering/users", () => DirectoryApi.Json($"[{User("a")},{User("b")}]"));

        var members = (await Source(api, new Dictionary<string, string> { ["Admins"] = "Administrator" }).ListMembersAsync(TestContext.CancellationToken))
            .ToDictionary(member => member.ExternalId);

        Assert.AreSequenceEqual(["Administrator"], members["a"].ConferredRoles);

        var reset = DateTimeOffset.UtcNow.AddSeconds(40).ToUnixTimeSeconds().ToString();
        var throttled = Okta().On("users", () => DirectoryApi.Status(HttpStatusCode.TooManyRequests, ("X-Rate-Limit-Reset", reset)));

        var limited = await Assert.ThrowsExactlyAsync<DirectoryRateLimitedException>(
            () => Source(throttled).ListMembersAsync(TestContext.CancellationToken));

        Assert.IsTrue(limited.RetryAfter > TimeSpan.FromSeconds(30) && limited.RetryAfter <= TimeSpan.FromSeconds(41),
            $"Waited {limited.RetryAfter} rather than until Okta's reset.");
    }

    // Why: a roster group Okta does not have is a misnamed setting, and read as empty it would be everybody leaving.
    [TestMethod]
    public async Task ARosterGroupOktaDoesNotHave_FailsTheRead()
    {
        var api = Okta(_ => "[]");

        await Assert.ThrowsExactlyAsync<DirectoryRefusedException>(() => Source(api).ListMembersAsync(TestContext.CancellationToken));
    }

    // Why: two groups of one name — one of Okta's and one imported — leave no way to tell which was meant, and reading
    // the wrong one would provision or archive the wrong people.
    [TestMethod]
    public async Task TwoGroupsOfTheRostersName_FailTheRead()
    {
        var api = Okta(name => $$$"""
            [{"id": "00g1", "profile": {"name": "{{{name}}}"}}, {"id": "00g2", "profile": {"name": "{{{name}}}"}}]
            """);

        await Assert.ThrowsExactlyAsync<DirectoryRefusedException>(() => Source(api).ListMembersAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task ABoundGroupOktaDoesNotHave_ConfersNothing()
    {
        var api = Okta(name => name is "Admins" ? "[]" : null)
            .On("groups/00gEngineering/users", () => DirectoryApi.Json($"[{User("a")}]"));

        var members = await Source(api, new Dictionary<string, string> { ["Admins"] = "Administrator" }).ListMembersAsync(TestContext.CancellationToken);

        Assert.IsEmpty(members.Single().ConferredRoles);
    }
}
