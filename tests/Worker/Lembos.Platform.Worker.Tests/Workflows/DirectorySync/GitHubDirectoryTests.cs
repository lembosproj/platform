using Lembos.Platform.Worker.Tests.Hosting;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>
/// The GitHub adapter, against the real organisation.
/// </summary>
/// <remarks>
/// Lives with the worker because that is where <see cref="GitHubDirectorySource"/> lives. It needs the app
/// host only for its configuration — the credentials are in the app host's user secrets — and never starts
/// it, so these run in seconds without a container.
/// <para>
/// Conditional on a token that can read an organisation's members being present in user secrets —
/// <c>github-directory-token</c> and <c>github-directory-org</c> — which it is not on a clean checkout or in CI. The App's
/// own exchange is the broker's now (ADR018); these prove the adapter reads a real roster with what it is handed. Skipping is reported as inconclusive rather
/// than passing: a green run that silently tested nothing is worse than a visible gap, because it makes the
/// adapter look covered.
/// </para>
/// <para>
/// These call GitHub for real. They assert the shape of what comes back rather than its contents — the
/// membership of an organisation is not a fixture and will change without this code changing.
/// </para>
/// </remarks>
[TestClass]
public class GitHubDirectoryTests
{
    public TestContext TestContext { get; set; } = null!;

    private static (GitHubDirectoryConfig Options, string Token)? Options() =>
        AppHostParameters.Get("github-directory-token") is { Length: > 0 } token
        && AppHostParameters.Get("github-directory-org") is { Length: > 0 } organization
            ? (new GitHubDirectoryConfig { Enabled = true, Organization = organization }, token)
            : null;

    private sealed class Handed(string token) : IDirectoryCredentials
    {
        public Task<string> TokenAsync(string? organization, CancellationToken cancellationToken) => Task.FromResult(token);
    }

    private static IDirectorySource SourceFor((GitHubDirectoryConfig Options, string Token) live)
    {
        var client = new HttpClient { BaseAddress = new Uri("https://api.github.com/") };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Lembos-Platform-Worker-Tests");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");

        // No role bindings: this test reads a real organisation and asserts only that the roster comes back.
        // Conferring roles from it would make the result depend on how that organisation happens to be
        // arranged today.
        return new GitHubDirectorySource(
            client, live.Options, new Handed(live.Token), new DirectoryRoleBindingsConfig(), new DirectoryAttributesConfig(),
            NullLogger<GitHubDirectorySource>.Instance);
    }

    // Why: the roster is read through GitHub's GraphQL members connection; reading it at all, page by page, proves
    // the query and the token's reach together, which a mock cannot.
    [TestMethod]
    public async Task TheOrganisationRosterCanBeRead()
    {
        if (Options() is not { } options)
        {
            Assert.Inconclusive(
                "No token to read an organisation with. Supply github-directory-token — one that can read its "
                + "members — and github-directory-org with `aspire secret set`.");
            return;
        }

        var members = await SourceFor(options).ListMembersAsync(TestContext.CancellationToken);

        Assert.IsNotEmpty(members, "The organisation reported no members at all.");

        // Every member must carry the two fields onboarding depends on. The external id is the mapping the
        // whole sync is keyed on — a blank one would silently provision everybody as the same person.
        foreach (var member in members)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(member.ExternalId), "A member came back with no id.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(member.Email), "A member came back with no address.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(member.DisplayName), "A member came back with no name.");
        }
    }

    // Why: the identifiers must be unique, because they become the external login's provider key and
    // therefore decide who is who. A duplicate would make two people collapse into one account, which is the
    // worst failure this component can have and is invisible until it happens.
    [TestMethod]
    public async Task MembersAreUniquelyIdentified()
    {
        if (Options() is not { } options)
        {
            Assert.Inconclusive("No token to read an organisation with is configured.");
            return;
        }

        var members = await SourceFor(options).ListMembersAsync(TestContext.CancellationToken);

        var distinct = members.Select(member => member.ExternalId).Distinct(StringComparer.Ordinal).Count();

        Assert.AreEqual(members.Count, distinct, "Two members share an external id.");
    }
}
