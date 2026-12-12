using System.Text;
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

    // Why: OpenTofu's index lists every version it published, betas and release candidates among them; one offered
    // beside the stable versions would read as the newest, and be picked.
    [TestMethod]
    public void TheOpenTofuIndex_YieldsStableVersions_NewestFirst()
    {
        using var index = JsonDocument.Parse("""
            {
              "versions": [
                { "id": "1.13.0-rc1", "files": [] },
                { "id": "1.12.12", "files": ["tofu_1.12.12_linux_amd64.zip"] },
                { "id": "1.13.9", "files": [] },
                { "id": "1.10.0-beta2", "files": [] },
                { "id": "1.11.14", "files": [] }
              ]
            }
            """);

        var releases = ToolReleaseCatalog.Stable(ToolReleaseCatalog.ParseOpenTofuIndex(index));

        CollectionAssert.AreEqual(
            new[] { "1.13.9", "1.12.12", "1.11.14" },
            releases.Select(release => release.Version).ToList());
    }

    // Why: Helm's tags arrive in git's pkt-line framing, each packet sized by its first four hex digits. A length read
    // wrongly shifts every packet after it, and the picker would offer object ids as versions.
    [TestMethod]
    public void AGitTagListing_YieldsTagNamesWithoutTheV()
    {
        var reply = Packet("e1c35b2e9d2755c94ec19dbb1b23e2759cd85789 refs/tags/v3.16.1\n")
                    + Packet("6552b336d885e80bc4fdcef18c5f141b44dd00e8 refs/tags/v4.0.0-rc.1\n")
                    + Packet("bd4c9c3428f94858e89260b59799e84db1bf0000 refs/tags/v4.3.3 peeled:69f3b1d9b27477b3fce4afc9317017fe7d7f03b5\n")
                    + "0000";

        var tags = ToolReleaseCatalog.ParseGitTags(Encoding.ASCII.GetBytes(reply));

        CollectionAssert.AreEqual(new[] { "3.16.1", "4.0.0-rc.1", "4.3.3" }, tags.ToList());
    }

    // Why: Helm's tags reach back to 1.0, and Helm 2 needs Tiller in the cluster, which the Worker never installs. A
    // pin on one would fail at the first run.
    [TestMethod]
    public async Task HelmTags_LeaveOutHelm2_AndPreReleases()
    {
        var reply = Packet("e1c35b2e9d2755c94ec19dbb1b23e2759cd85789 refs/tags/v2.17.0\n")
                    + Packet("6552b336d885e80bc4fdcef18c5f141b44dd00e8 refs/tags/v3.16.1\n")
                    + Packet("bd4c9c3428f94858e89260b59799e84db1bf0000 refs/tags/v4.0.0-rc.1\n")
                    + Packet("69f3b1d9b27477b3fce4afc9317017fe7d7f03b5 refs/tags/v4.3.3\n")
                    + "0000";

        using var content = new MemoryStream(Encoding.ASCII.GetBytes(reply));
        var stable = ToolReleaseCatalog.Stable(await ToolReleaseCatalog.ParseHelmTagsAsync(content, CancellationToken.None));

        CollectionAssert.AreEqual(new[] { "4.3.3", "3.16.1" }, stable.Select(release => release.Version).ToList());
    }

    // Why: a reply that is not pkt-line framed — an error page, a proxy's login form — must fail the read, which is not
    // kept, rather than be read as no versions for an hour.
    [TestMethod]
    public void AReplyThatIsNotPacketFramed_IsRefused()
    {
        Assert.ThrowsExactly<InvalidDataException>(() =>
            ToolReleaseCatalog.ParseGitTags("<html>Sign in</html>"u8.ToArray()).ToList());
    }

    private static string Packet(string payload) => $"{payload.Length + 4:x4}{payload}";
}
