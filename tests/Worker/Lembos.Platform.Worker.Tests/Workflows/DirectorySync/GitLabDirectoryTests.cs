using System.Net;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>A GitLab group read as the directory, against a controlled API.</summary>
[TestClass]
public class GitLabDirectoryTests
{
    public TestContext TestContext { get; set; } = null!;

    private static string Member(int id, string username, string state = "active", string? name = null, string? email = null) =>
        $$"""{"id": {{id}}, "username": "{{username}}", "state": "{{state}}", "name": {{(name is null ? "null" : $"\"{name}\"")}}, "email": {{(email is null ? "null" : $"\"{email}\"")}}, "web_url": "https://git.example.org/{{username}}"}""";

    private static GitLabDirectorySource Source(
        DirectoryApi api,
        Dictionary<string, string>? bindings = null,
        DirectoryAttributesConfig? attributes = null) =>
        new(api.Client("https://git.example.org/api/v4/"),
            new GitLabDirectoryConfig
            {
                Enabled = true,
                Url = new Uri("https://git.example.org"),
                Group = "acme/engineering"
            },
            new IssuedDirectoryTokens(),
            new DirectoryRoleBindingsConfig(bindings ?? []),
            attributes ?? new DirectoryAttributesConfig(),
            NullLogger<GitLabDirectorySource>.Instance);

    // Why: a page missed from the snapshot reads as everybody on it having left. GitLab says when there is another
    // page in x-next-page, so the read follows it to the end rather than stopping at a short page or the first one.
    [TestMethod]
    public async Task EveryPageIsRead_UntilGitLabSaysThereIsNoNext()
    {
        var api = new DirectoryApi()
            .On("members/all?per_page=100&page=1", () => DirectoryApi.Json($"[{Member(1, "ada")},{Member(2, "bob")}]", ("x-next-page", "2")))
            .On("members/all?per_page=100&page=2", () => DirectoryApi.Json($"[{Member(3, "cy")}]", ("x-next-page", "")));

        var members = await Source(api).ListMembersAsync(TestContext.CancellationToken);

        Assert.AreSequenceEqual(["1", "2", "3"], members.Select(member => member.ExternalId).Order().ToList());
        Assert.AreEqual(IssuedDirectoryTokens.For(null), api.Requests[0].Headers.GetValues("PRIVATE-TOKEN").Single());
        Assert.AreEqual("/api/v4/groups/acme%2Fengineering/members/all", api.Requests[0].RequestUri!.AbsolutePath);
    }

    // Why: blocking is how GitLab says someone has left, and the bot users behind access tokens are listed as members
    // like anyone else. Provisioning either would hand an account to someone, or something, that is not a person here.
    [TestMethod]
    public async Task BlockedUsersAndTokenBots_AreNotMembers()
    {
        var api = new DirectoryApi().On("members/all", () => DirectoryApi.Json($"""
            [{Member(1, "ada")}, {Member(2, "gone", state: "blocked")}, {Member(3, "project_12_bot_9f2a")},
             {Member(4, "group_7_bot")}, {Member(5, "service_account_group_7_ci")}, {Member(6, "project_manager")}]
            """, ("x-next-page", "")));

        var members = await Source(api).ListMembersAsync(TestContext.CancellationToken);

        Assert.AreSequenceEqual(["ada", "project_manager"],
            members.Select(member => member.DisplayName).Order().ToList());
    }

    // Why: GitLab gives an address only for enterprise users, and only to owners. Without the no-reply form, everyone
    // else would be provisioned without the unique address Identity requires.
    [TestMethod]
    public async Task AnAddressGitLabWithholds_IsTheInstancesNoReplyOne()
    {
        var api = new DirectoryApi().On("members/all", () => DirectoryApi.Json(
            $"[{Member(5, "ada", name: "Ada Lovelace")}, {Member(6, "bob", email: "bob@acme.example")}]", ("x-next-page", "")));

        var members = (await Source(api).ListMembersAsync(TestContext.CancellationToken)).ToDictionary(member => member.ExternalId);

        Assert.AreEqual("5-ada@users.noreply.git.example.org", members["5"].Email);
        Assert.AreEqual("Ada Lovelace", members["5"].DisplayName);
        Assert.AreEqual("bob@acme.example", members["6"].Email);
        Assert.AreEqual("bob", members["6"].DisplayName);
    }

    // Why: the binding is the feature, and a binding naming a group that is gone is a misconfiguration that must not
    // also stop everyone else being onboarded.
    [TestMethod]
    public async Task ABoundSubgroupConfersItsRole_AndAMissingOneConfersNothing()
    {
        var api = new DirectoryApi()
            .On("groups/acme%2Fengineering%2Fplatform/members/all", () => DirectoryApi.Json($"[{Member(1, "ada")}]", ("x-next-page", "")))
            .On("groups/acme%2Fengineering/members/all", () => DirectoryApi.Json($"[{Member(1, "ada")},{Member(2, "bob")}]", ("x-next-page", "")));

        var members = (await Source(api, new Dictionary<string, string>
        {
            ["acme/engineering/platform"] = "Administrator",
            ["acme/engineering/gone"] = "Maintainer"
        }).ListMembersAsync(TestContext.CancellationToken))
            .ToDictionary(member => member.ExternalId);

        Assert.AreSequenceEqual(["Administrator"], members["1"].ConferredRoles);
        Assert.IsEmpty(members["2"].ConferredRoles);
    }

    // Why: the roster's own group refused or missing, read as empty, is the whole organisation leaving. It has to fail
    // the run instead, so the deprovisioning guard is never the only thing standing between a revoked token and
    // everyone archived.
    [TestMethod]
    public async Task ARefusedOrMissingRoster_FailsRatherThanReadingAsEmpty()
    {
        var refused = new DirectoryApi().On("members/all", () => DirectoryApi.Status(HttpStatusCode.Unauthorized));
        var missing = new DirectoryApi();

        await Assert.ThrowsExactlyAsync<DirectoryRefusedException>(() => Source(refused).ListMembersAsync(TestContext.CancellationToken));
        await Assert.ThrowsExactlyAsync<DirectoryRefusedException>(() => Source(missing).ListMembersAsync(TestContext.CancellationToken));
    }

    // Why: a rate limit is the one failure that clears on its own, so it must reach the activity as the exception it
    // retries, with how long GitLab asked for.
    [TestMethod]
    public async Task ARateLimit_AsksToRetryAfterWhatGitLabSaid()
    {
        var api = new DirectoryApi().On("members/all", () => DirectoryApi.Status(HttpStatusCode.TooManyRequests, ("Retry-After", "30")));

        var limited = await Assert.ThrowsExactlyAsync<DirectoryRateLimitedException>(
            () => Source(api).ListMembersAsync(TestContext.CancellationToken));

        Assert.AreEqual(TimeSpan.FromSeconds(30), limited.RetryAfter);
    }

    // Why: rewriting a field is one setting, and it replaces GitLab's own choice rather than sitting behind it — while
    // a member missing the chosen field still gets an address rather than none.
    [TestMethod]
    public async Task ARewrittenAttribute_ReplacesGitLabsOwn()
    {
        var api = new DirectoryApi().On("members/all", () => DirectoryApi.Json("""
            [{"id": 1, "username": "ada", "state": "active", "email": "ada@acme.example", "public_email": "ada@public.example"},
             {"id": 2, "username": "bob", "state": "active", "email": "bob@acme.example"}]
            """, ("x-next-page", "")));

        var members = (await Source(api, attributes: new DirectoryAttributesConfig { Email = ["public_email"] })
            .ListMembersAsync(TestContext.CancellationToken)).ToDictionary(member => member.ExternalId);

        Assert.AreEqual("ada@public.example", members["1"].Email);
        Assert.AreEqual("2-bob@users.noreply.git.example.org", members["2"].Email);
    }
}
