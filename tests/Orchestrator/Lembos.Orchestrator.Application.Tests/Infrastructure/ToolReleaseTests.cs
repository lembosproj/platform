using System.Text.Json;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Releases;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// The releases a version pin may name: what the handler asks for, and how a publisher's index is read.
/// </summary>
[TestClass]
public class ToolReleaseTests
{
    private sealed class RecordingCatalog : IToolReleaseCatalog
    {
        public List<BlueprintToolType> Asked { get; } = [];

        public Task<IReadOnlyList<ToolReleaseModel>> ListAsync(BlueprintToolType tool, CancellationToken ct = default)
        {
            Asked.Add(tool);
            return Task.FromResult<IReadOnlyList<ToolReleaseModel>>([new ToolReleaseModel("1.9.5")]);
        }
    }

    // Why: the tool arrives as a string and is parsed where the error can name the accepted values, so "tf"
    // is refused with the three names rather than reaching the catalog as a value it has no index for.
    [TestMethod]
    public async Task AToolOutsideTheSet_IsRefusedNamingTheAcceptedValues()
    {
        var catalog = new RecordingCatalog();

        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(async () =>
            await new ListToolReleasesQueryHandler(catalog).Handle(new ListToolReleasesQuery("tf"), CancellationToken.None));

        Assert.Contains("TERRAFORM", refusal.Message);
        Assert.Contains("HELM", refusal.Message);
        Assert.IsEmpty(catalog.Asked);
    }

    [TestMethod]
    public async Task AStandardTool_IsAskedOfTheCatalog_CaseInsensitively()
    {
        var catalog = new RecordingCatalog();

        var releases = await new ListToolReleasesQueryHandler(catalog)
            .Handle(new ListToolReleasesQuery("helm"), CancellationToken.None);

        Assert.AreEqual("1.9.5", releases.Single().Version);
        CollectionAssert.AreEqual(new[] { BlueprintToolType.Helm }, catalog.Asked);
    }

    // Why: the index names every version HashiCorp ever shipped, alphas and release candidates included, in
    // the order a JSON object happens to hold them. What the picker offers is the stable line, newest first —
    // and "newest" has to be numeric, or 1.9.5 sorts above 1.10.0.
    [TestMethod]
    public void TheHashiCorpIndex_YieldsStableVersions_NewestFirst()
    {
        using var index = JsonDocument.Parse("""
            {
              "name": "terraform",
              "versions": {
                "0.11.14": { "version": "0.11.14", "builds": [] },
                "1.9.5": { "version": "1.9.5", "builds": [] },
                "1.10.0-alpha20240926": { "version": "1.10.0-alpha20240926", "builds": [] },
                "1.10.0": { "version": "1.10.0", "builds": [] },
                "1.9.5-rc1": { "version": "1.9.5-rc1", "builds": [] }
              }
            }
            """);

        var releases = ToolReleaseCatalog.Stable(ToolReleaseCatalog.ParseHashiCorpIndex(index));

        CollectionAssert.AreEqual(
            new[] { "1.10.0", "1.9.5", "0.11.14" },
            releases.Select(release => release.Version).ToList());
    }

    // Why: Helm tags carry a leading v the platform never writes, and GitHub lists drafts and pre-releases in
    // the same array as releases. A draft offered as a version is a pin on something nobody can download.
    [TestMethod]
    public void GitHubReleases_YieldTagsWithoutTheV_SkippingDraftsAndPreReleases()
    {
        using var releases = JsonDocument.Parse("""
            [
              { "tag_name": "v3.17.0-rc.1", "draft": false, "prerelease": true },
              { "tag_name": "v3.16.2", "draft": false, "prerelease": false },
              { "tag_name": "v3.16.3", "draft": true, "prerelease": false },
              { "tag_name": "v3.16.1", "draft": false, "prerelease": false }
            ]
            """);

        var stable = ToolReleaseCatalog.Stable(ToolReleaseCatalog.ParseGitHubReleases(releases));

        CollectionAssert.AreEqual(
            new[] { "3.16.2", "3.16.1" },
            stable.Select(release => release.Version).ToList());
    }

    // Why: OpenTofu's releases are read from its tags, each tag a version; a beta or a release candidate offered beside
    // them would read as the newest, and be picked.
    [TestMethod]
    public void GitHubTags_YieldVersionsWithoutTheV_LeavingOutPreReleases_NewestFirst()
    {
        using var tags = JsonDocument.Parse("""
            [
              { "name": "v1.13.9" },
              { "name": "v1.13.0-rc1" },
              { "name": "v1.12.12" },
              { "name": "v1.11.14" },
              { "name": "v1.10.0-beta2" }
            ]
            """);

        var stable = ToolReleaseCatalog.Stable(ToolReleaseCatalog.ParseGitHubTags(tags));

        CollectionAssert.AreEqual(
            new[] { "1.13.9", "1.12.12", "1.11.14" },
            stable.Select(release => release.Version).ToList());
    }
}
