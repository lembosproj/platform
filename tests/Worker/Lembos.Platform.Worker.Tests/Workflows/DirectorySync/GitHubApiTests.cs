using System.Net;
using System.Text;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>
/// The GitHub adapter against a controlled API.
/// </summary>
/// <remarks>
/// Complements the live test rather than repeating it. The live one proves the credentials and the
/// installation are real; these prove the behaviour that a healthy organisation never exercises — paging,
/// rate limits, unions across organisations, and the difference between a failure worth retrying and one
/// that will fail identically forever.
/// </remarks>
[TestClass]
public class GitHubApiTests
{
    public TestContext TestContext { get; set; } = null!;

    private static HttpResponseMessage GraphQlError(string type, string message) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $$"""{"errors": [{"type": "{{type}}", "message": "{{message}}"}]}""",
                Encoding.UTF8,
                "application/json")
        };

    // Why: the roster is read a cursor at a time, so a loop that stopped after the first page would drop
    // everyone beyond it — and members missing from a snapshot read as departures, which is what the
    // deprovisioning guard exists to catch. 150 members forces a second page.
    [TestMethod]
    public async Task EveryPageOfMembersIsRead()
    {
        var github = new GitHubApiMock().WithOrganization("acme",
            [.. Enumerable.Range(1, 150).Select(index => (index.ToString(), $"user{index}"))]);

        var members = await github.Source("acme").ListMembersAsync(TestContext.CancellationToken);

        Assert.HasCount(150, members);
    }

    // Why: the whole point of the enrichment. A list rendering a handle, a no-reply address and no picture is
    // technically correct and unreadable — these are the fields that make it a directory of people.
    [TestMethod]
    public async Task AMembersDetailsAreReadFromTheDirectory()
    {
        var github = new GitHubApiMock().WithOrganization("acme", new GitHubApiMock.Member(
            Id: "7",
            Login: "ada",
            Name: "Ada Lovelace",
            Email: "ada@acme.test",
            AvatarUrl: "https://avatars.test/ada.png",
            ProfileUrl: "https://github.test/ada"));

        var member = (await github.Source("acme").ListMembersAsync(TestContext.CancellationToken)).Single();

        Assert.AreEqual("Ada Lovelace", member.DisplayName);
        Assert.AreEqual("ada@acme.test", member.Email);
        Assert.AreEqual("https://avatars.test/ada.png", member.AvatarUrl);
        Assert.AreEqual("https://github.test/ada", member.ProfileUrl);
    }

    // Why: most people publish neither a name nor an address. The fallbacks are what keep a directory of
    // handles usable — and the no-reply address in particular has to stay exactly what it always was, because
    // it is already the sign-in name of everybody provisioned before the enrichment existed.
    [TestMethod]
    public async Task AMemberWithNothingPublishedFallsBackToTheirHandle()
    {
        var github = new GitHubApiMock().WithOrganization("acme",
            new GitHubApiMock.Member(Id: "7", Login: "ada"));

        var member = (await github.Source("acme").ListMembersAsync(TestContext.CancellationToken)).Single();

        Assert.AreEqual("ada", member.DisplayName);
        Assert.AreEqual("7+ada@users.noreply.github.com", member.Email);
    }

    // Why: an empty string and a missing field mean the same thing to a person and different things to a JSON
    // parser. A member who cleared their name would otherwise be rendered as a blank cell.
    [TestMethod]
    public async Task AnEmptyNameIsTreatedAsNoName()
    {
        var github = new GitHubApiMock().WithOrganization("acme",
            new GitHubApiMock.Member(Id: "7", Login: "ada", Name: "", Email: ""));

        var member = (await github.Source("acme").ListMembersAsync(TestContext.CancellationToken)).Single();

        Assert.AreEqual("ada", member.DisplayName);
        Assert.Contains("noreply", member.Email);
    }

    // Why: the binding is the feature. Membership of a team is what confers a role, so that an organisation
    // does not need somebody holding a local administrator account just to have an administrator.
    [TestMethod]
    public async Task TeamMembershipConfersTheBoundRole()
    {
        var github = new GitHubApiMock()
            .WithOrganization("acme", ("1", "ada"), ("2", "grace"))
            .WithTeam("acme", "platform-admins", "1");

        var members = await github
            .Source("acme", new Dictionary<string, string> { ["platform-admins"] = "Administrator" })
            .ListMembersAsync(TestContext.CancellationToken);

        var ada = members.Single(member => member.ExternalId == "1");
        var grace = members.Single(member => member.ExternalId == "2");

        Assert.AreSequenceEqual(["Administrator"], [.. ada.ConferredRoles], SequenceOrder.InAnyOrder);
        Assert.IsEmpty(grace.ConferredRoles);
    }

    // Why: somebody in two bound teams holds both roles. Taking the first would make what a person may do
    // depend on the order a dictionary happened to enumerate in.
    [TestMethod]
    public async Task MembershipOfSeveralBoundTeamsConfersEachRole()
    {
        var github = new GitHubApiMock()
            .WithOrganization("acme", ("1", "ada"))
            .WithTeam("acme", "platform-admins", "1")
            .WithTeam("acme", "platform-eng", "1");

        var members = await github
            .Source("acme", new Dictionary<string, string>
            {
                ["platform-admins"] = "Administrator",
                ["platform-eng"] = "Maintainer"
            })
            .ListMembersAsync(TestContext.CancellationToken);

        Assert.AreSequenceEqual(
            ["Administrator", "Maintainer"], [.. members.Single().ConferredRoles], SequenceOrder.InAnyOrder);
    }

    // Why: a binding naming a team that does not exist is a misconfiguration, and refusing the whole run over
    // it would stop the onboarding that has nothing to do with roles. The people still arrive; they are simply
    // conferred nothing.
    [TestMethod]
    public async Task ABindingForAMissingTeamConfersNothingAndStillOnboards()
    {
        var github = new GitHubApiMock().WithOrganization("acme", ("1", "ada"));

        var members = await github
            .Source("acme", new Dictionary<string, string> { ["typo-team"] = "Administrator" })
            .ListMembersAsync(TestContext.CancellationToken);

        Assert.HasCount(1, members);
        Assert.IsEmpty(members[0].ConferredRoles);
    }

    // Why: a team larger than one page is the ordinary case for whichever team confers Contributor, and a
    // half-read team silently strips the role from everybody past the boundary.
    [TestMethod]
    public async Task EveryPageOfATeamIsRead()
    {
        var members = Enumerable.Range(1, 150).Select(index => (index.ToString(), $"user{index}")).ToArray();

        var github = new GitHubApiMock()
            .WithOrganization("acme", members)
            .WithTeam("acme", "everyone", [.. members.Select(member => member.Item1)]);

        var read = await github
            .Source("acme", new Dictionary<string, string> { ["everyone"] = "Contributor" })
            .ListMembersAsync(TestContext.CancellationToken);

        Assert.AreEqual(150, read.Count(member => member.ConferredRoles.Contains("Contributor")));
    }

    // Why: one person in two organisations must be one account. Counting them twice would provision twice
    // and, worse, skew the deprovisioning guard's arithmetic — the guard reasons about how many accounts
    // exist, so a double count changes what it is willing to archive.
    [TestMethod]
    public async Task MembersInSeveralOrganisationsAreCountedOnce()
    {
        var github = new GitHubApiMock()
            .WithOrganization("acme", ("1", "alice"), ("2", "bob"))
            .WithOrganization("acme-labs", ("2", "bob"), ("3", "carol"));

        var members = await github.Source("acme, acme-labs").ListMembersAsync(TestContext.CancellationToken);

        Assert.HasCount(3, members);
        Assert.AreSequenceEqual(
            ["1", "2", "3"], [.. members.Select(member => member.ExternalId)], SequenceOrder.InAnyOrder);
    }

    // Why: GraphQL answers 200 with an errors array, so a caller checking only the status code reads a refusal
    // as an empty roster — and an empty roster is every member of the organisation leaving at once.
    [TestMethod]
    public async Task AGraphQlErrorIsNotReadAsAnEmptyRoster()
    {
        var github = new GitHubApiMock().WithOrganization("acme", ("1", "ada"));
        github.MemberListFailure = GraphQlError("FORBIDDEN", "Resource not accessible by integration");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => github.Source("acme").ListMembersAsync(TestContext.CancellationToken));
    }

    // Why: GraphQL's budget is measured in points rather than requests, so exhaustion arrives inside a 200
    // carrying RATE_LIMITED, with no remaining-count header to read. Treating it as a generic failure would
    // give up on the one condition that clears on its own.
    [TestMethod]
    public async Task AGraphQlRateLimitIsRecognisedAsRetryable()
    {
        var github = new GitHubApiMock().WithOrganization("acme", ("1", "ada"));
        github.MemberListFailure = GraphQlError("RATE_LIMITED", "API rate limit exceeded");

        var exception = await Assert.ThrowsExactlyAsync<DirectoryRateLimitedException>(
            () => github.Source("acme").ListMembersAsync(TestContext.CancellationToken));

        Assert.IsGreaterThan(TimeSpan.Zero, exception.RetryAfter);
    }

    // Why: the point budget refills when x-ratelimit-reset says. A fixed five-minute wait spent the retry attempts on
    // the same refusal, and the sync gave up long before the hour was over.
    [TestMethod]
    public async Task AGraphQlRateLimit_WaitsUntilTheBudgetResets_OrAnHourWhenUnsaid()
    {
        // Given
        var stated = GraphQlError("RATE_LIMITED", "API rate limit exceeded");
        stated.Headers.Add("x-ratelimit-reset", DateTimeOffset.UtcNow.AddMinutes(40).ToUnixTimeSeconds().ToString());
        var withReset = new GitHubApiMock().WithOrganization("acme", ("1", "ada"));
        withReset.MemberListFailure = stated;
        var unsaid = new GitHubApiMock().WithOrganization("acme", ("1", "ada"));
        unsaid.MemberListFailure = GraphQlError("RATE_LIMITED", "API rate limit exceeded");

        // When
        var untilReset = await Assert.ThrowsExactlyAsync<DirectoryRateLimitedException>(
            () => withReset.Source("acme").ListMembersAsync(TestContext.CancellationToken));
        var anHour = await Assert.ThrowsExactlyAsync<DirectoryRateLimitedException>(
            () => unsaid.Source("acme").ListMembersAsync(TestContext.CancellationToken));

        // Then
        Assert.IsGreaterThan(TimeSpan.FromMinutes(35), untilReset.RetryAfter);
        Assert.AreEqual(TimeSpan.FromHours(1), anHour.RetryAfter);
    }

    // Why: the secondary rate limit is the one that surprises people. It arrives as 403 with a retry-after
    // and is invisible in x-ratelimit-remaining, so code that only watches the budget walks straight into
    // it. Recognising it is what lets the workflow back off instead of hammering a limit it has already hit.
    [TestMethod]
    public async Task ASecondaryRateLimitIsRecognisedAsRetryable()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("You have exceeded a secondary rate limit.")
        };
        response.Headers.Add("retry-after", "60");

        var github = new GitHubApiMock().WithOrganization("acme", ("1", "alice"));
        github.MemberListFailure = response;

        var exception = await Assert.ThrowsExactlyAsync<DirectoryRateLimitedException>(
            () => github.Source("acme").ListMembersAsync(TestContext.CancellationToken));

        Assert.AreEqual(TimeSpan.FromSeconds(60), exception.RetryAfter);
    }

    // Why: an exhausted REST budget reports no retry-after at all, only that nothing remains and when it
    // resets. The App's own auth still goes over REST, so this path is still reachable.
    [TestMethod]
    public async Task AnExhaustedBudgetIsRecognisedAsRetryable()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("API rate limit exceeded.")
        };
        response.Headers.Add("x-ratelimit-remaining", "0");
        response.Headers.Add("x-ratelimit-reset",
            DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds().ToString());

        var github = new GitHubApiMock().WithOrganization("acme", ("1", "alice"));
        github.MemberListFailure = response;

        var exception = await Assert.ThrowsExactlyAsync<DirectoryRateLimitedException>(
            () => github.Source("acme").ListMembersAsync(TestContext.CancellationToken));

        Assert.IsGreaterThan(TimeSpan.FromMinutes(25), exception.RetryAfter);
    }

    // Why: THE distinction that matters. A plain 403 means the App lacks the permission or is not installed,
    // and it will fail identically forever — retrying it burns the retry budget and, worse, buries a
    // misconfiguration under a retry count where it reads as flakiness.
    [TestMethod]
    public async Task APermissionFailureIsNotTreatedAsARateLimit()
    {
        var github = new GitHubApiMock().WithOrganization("acme", ("1", "alice"));
        github.MemberListFailure = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("Resource not accessible by integration.")
        };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => github.Source("acme").ListMembersAsync(TestContext.CancellationToken));
    }

    // Why: an App installed on several organisations must read the one it was asked about. A token for the wrong one
    // would provision this platform from somebody else's roster — a failure that looks entirely successful, which is
    // the worst kind.
    [TestMethod]
    public async Task EachOrganisationIsReadWithATokenIssuedForIt()
    {
        var github = new GitHubApiMock()
            .WithOrganization("someone-else", ("9", "stranger"))
            .WithOrganization("acme", ("1", "alice"));

        var members = await github.Source("acme").ListMembersAsync(TestContext.CancellationToken);

        Assert.HasCount(1, members);
        Assert.AreEqual("1", members[0].ExternalId);
        Assert.AreSequenceEqual(["acme"], github.Tokens.Asked);
        Assert.IsTrue(github.Requests.All(request =>
            request.Headers.Authorization?.ToString() == $"Bearer {IssuedDirectoryTokens.For("acme")}"));
    }

    // Why: the external id anchors identity — it becomes the external login's provider key, and the platform's
    // own id is derived from it. GraphQL offers a node id that looks like the natural choice; adopting it
    // would orphan every account provisioned before this change, duplicate each person, and archive the
    // originals as leavers on the same run. databaseId is the number REST returned.
    [TestMethod]
    public async Task TheExternalIdIsTheNumericIdNotTheLogin()
    {
        var github = new GitHubApiMock().WithOrganization("acme", ("4242", "alice"));

        var members = await github.Source("acme").ListMembersAsync(TestContext.CancellationToken);

        Assert.AreEqual("4242", members[0].ExternalId);
        Assert.Contains("4242", members[0].Email);
    }
}
