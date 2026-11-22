using System.Net;
using System.Security.Claims;
using Lembos.Core.Organization;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// What a sign-in through the directory's provider says of the person's membership, provider by provider (ADR010).
/// </summary>
/// <remarks>
/// A refusal here holds even while the sync is broken, so only an answer that cannot be wrong refuses; the rest say
/// nothing, and an account already made is let in for the sync to judge.
/// </remarks>
[TestClass]
public class DirectoryMembershipTests
{
    public TestContext TestContext { get; set; } = null!;

    private static ClaimsPrincipal Signed(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(claim => new Claim(claim.Type, claim.Value)), "test"));

    private static DirectoryMembership Membership(
        ExternalProviderType type,
        string group,
        Func<HttpRequestMessage, HttpResponseMessage>? github = null,
        UserManagementMode mode = UserManagementMode.DirectorySourced)
    {
        var config = new IdentityServerConfig();
        config.Identity.ExternalProviders["corp"] = new ExternalProviderConfig { Enabled = true, Type = type };
        config.Identity.Directory = new DirectoryConfig { Provider = "corp", Group = group };

        return new DirectoryMembership(
            Options.Create(config),
            new UserManagementConfig { Mode = mode },
            new GitHubFactory(github ?? (_ => new HttpResponseMessage(HttpStatusCode.NotFound))),
            NullLogger<DirectoryMembership>.Instance);
    }

    // ── Which sign-ins ──

    // Why: a self-managed platform has no directory to ask, and a sign-in through any other provider is not the
    // directory's to answer — refusing either would lock out people nothing says have left.
    [TestMethod]
    [DataRow(UserManagementMode.SelfManaged, "corp")]
    [DataRow(UserManagementMode.DirectorySourced, "partners")]
    public async Task OnlyTheDirectorysOwnSignIns_AreAsked(UserManagementMode mode, string provider) =>
        Assert.IsNull(await Membership(ExternalProviderType.Okta, "Engineering", mode: mode)
            .CheckAsync(provider, Signed(("groups", "Sales")), null, TestContext.CancellationToken));

    // ── Entra and Okta ──

    [TestMethod]
    public async Task AGroupClaimListingTheGroup_IsAMember() =>
        Assert.AreEqual(MembershipAnswer.Member, (await Membership(ExternalProviderType.Okta, "Engineering")
            .CheckAsync("corp", Signed(("groups", "Everyone"), ("groups", "engineering")), null,
                TestContext.CancellationToken))!.Answer);

    // Why: the whole point of asking at sign-in — somebody the directory no longer lists is refused before the sync,
    // which may be failing, archives them.
    [TestMethod]
    public async Task AGroupClaimWithoutTheGroup_IsNotAMember() =>
        Assert.AreEqual(MembershipAnswer.NotMember, (await Membership(ExternalProviderType.Entra, "8f1c…group")
            .CheckAsync("corp", Signed(("groups", "0a2b…other")), null, TestContext.CancellationToken))!.Answer);

    // Why: a provider that sends no groups claim has said nothing, and reading that as "not a member" would refuse
    // everybody the moment the claim is misconfigured.
    [TestMethod]
    public async Task NoGroupClaim_IsNoAnswer() =>
        Assert.AreEqual(MembershipAnswer.Unknown, (await Membership(ExternalProviderType.Okta, "Engineering")
            .CheckAsync("corp", Signed(("sub", "00u1")), null, TestContext.CancellationToken))!.Answer);

    // Why: past a token's limit Entra names where to ask instead of listing the groups, and the group being absent
    // from a list that was cut short says nothing.
    [TestMethod]
    public void EntrasOverage_IsNoAnswer() =>
        Assert.AreEqual(MembershipAnswer.Unknown, DirectoryMembership.Entra(
            Signed(("_claim_names", """{"groups":"src1"}"""), ("groups", "0a2b…other")), "8f1c…group").Answer);

    [TestMethod]
    public void AClaimKeptAsJson_IsReadAsItsValues() =>
        Assert.AreSequenceEqual(["Everyone", "Engineering"],
            DirectoryMembership.Values(Signed(("groups", """["Everyone","Engineering"]""")), "groups"));

    // ── GitLab ──

    [TestMethod]
    [DataRow("groups", "acme/platform")]
    [DataRow("groups_direct", "acme")]
    [DataRow("groups_direct", "acme/platform")]
    public void GitLabListingTheGroup_OrAnAncestorDirectly_IsAMember(string claim, string listed) =>
        Assert.AreEqual(MembershipAnswer.Member,
            DirectoryMembership.GitLab(Signed((claim, listed)), "acme/platform").Answer);

    // Why: the roster reads members of groups shared with the group too, which neither of GitLab's claims lists — so
    // its silence must not refuse somebody the sync would provision.
    [TestMethod]
    public void GitLabNotListingTheGroup_IsNoAnswer() =>
        Assert.AreEqual(MembershipAnswer.Unknown,
            DirectoryMembership.GitLab(Signed(("groups", "acme/sales"), ("groups_direct", "acme-platform")), "acme/platform").Answer);

    // ── GitHub ──

    private static HttpResponseMessage GitHub(HttpStatusCode status, string? state = null, string? scopes = "read:org, read:user")
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(state is null ? """{"message": "Not Found"}""" : $$"""{"state": "{{state}}"}""")
        };

        if (scopes is not null)
            response.Headers.Add("X-OAuth-Scopes", scopes);

        return response;
    }

    [TestMethod]
    public async Task AnActiveMembershipOfAnyOrganisation_IsAMember()
    {
        var asked = new List<string>();
        var membership = await Membership(ExternalProviderType.GitHub, "acme, acme-labs", request =>
            {
                asked.Add(request.RequestUri!.AbsolutePath);
                return request.RequestUri.AbsolutePath.EndsWith("/acme-labs")
                    ? GitHub(HttpStatusCode.OK, "active")
                    : GitHub(HttpStatusCode.NotFound);
            })
            .CheckAsync("corp", Signed(), "gho_person", TestContext.CancellationToken);

        Assert.AreEqual(MembershipAnswer.Member, membership!.Answer);
        Assert.AreSequenceEqual(["/user/memberships/orgs/acme", "/user/memberships/orgs/acme-labs"], asked);
    }

    [TestMethod]
    public async Task NoMembershipFromATokenThatMayReadIt_IsNotAMember() =>
        Assert.AreEqual(MembershipAnswer.NotMember, (await Membership(ExternalProviderType.GitHub, "acme",
                _ => GitHub(HttpStatusCode.NotFound))
            .CheckAsync("corp", Signed(), "gho_person", TestContext.CancellationToken))!.Answer);

    // Why: without read:org GitHub answers 404 for an organisation the person does belong to, and believing it would
    // refuse every member signed in before the scope was asked for.
    [TestMethod]
    public async Task NoMembershipFromATokenWithoutReadOrg_IsNoAnswer() =>
        Assert.AreEqual(MembershipAnswer.Unknown, (await Membership(ExternalProviderType.GitHub, "acme",
                _ => GitHub(HttpStatusCode.NotFound, scopes: "read:user"))
            .CheckAsync("corp", Signed(), "gho_person", TestContext.CancellationToken))!.Answer);

    // Why: an invitation not yet accepted is not membership on GitHub either, and the person can do something about it.
    [TestMethod]
    public async Task APendingInvitation_IsNotAMember_AndSaysToAcceptIt()
    {
        var membership = await Membership(ExternalProviderType.GitHub, "acme", _ => GitHub(HttpStatusCode.OK, "pending"))
            .CheckAsync("corp", Signed(), "gho_person", TestContext.CancellationToken);

        Assert.AreEqual(MembershipAnswer.NotMember, membership!.Answer);
        StringAssert.Contains(membership.Reason, "invitation to acme");
    }

    [TestMethod]
    public async Task GitHubFailing_IsNoAnswer() =>
        Assert.AreEqual(MembershipAnswer.Unknown, (await Membership(ExternalProviderType.GitHub, "acme",
                _ => GitHub(HttpStatusCode.BadGateway))
            .CheckAsync("corp", Signed(), "gho_person", TestContext.CancellationToken))!.Answer);

    private sealed class GitHubFactory(Func<HttpRequestMessage, HttpResponseMessage> answer) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new Answering(answer)) { BaseAddress = new Uri("https://api.github.com/") };

        private sealed class Answering(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(answer(request));
        }
    }
}
