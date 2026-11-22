using System.Text;
using System.Text.RegularExpressions;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;

namespace Lembos.Platform.Worker.Tests.Tools.Execution.Toolchain;

/// <summary>
/// That every Terraform, OpenTofu and Helm the platform is tested with resolves, without reaching the release servers.
/// </summary>
/// <remarks>
/// Against the checksum files each project published for the release, recorded under <c>Toolchain/Published</c>:
/// the archive name the fetch would ask for on each platform has to be one the release lists. Terraform's and
/// OpenTofu's are checked under their publisher's own signature with the key the Worker trusts, so the recording cannot
/// have been edited. The online tests (<see cref="OnlineToolchainAttribute"/>) fetch the same releases and hold what is
/// published now to these recordings.
/// </remarks>
[TestClass]
public partial class PinnedReleasesTests
{
    // Why: a pinned version that HashiCorp never published for a platform fails on the first run there, as a 404 in
    // the middle of somebody's plan. Checked under the release key, so the proof is HashiCorp's and not the fixture's.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.TerraformReleases), typeof(TestedToolchains))]
    public void EachTestedTerraform_IsPublishedForEveryPlatform_UnderHashiCorpsSignature(string version)
    {
        var sums = TestedToolchains.Recorded(TestedToolchains.TerraformSums(version));
        var signature = TestedToolchains.Recorded($"{TestedToolchains.TerraformSums(version)}.sig");

        foreach (var (platform, architecture) in TestedToolchains.Platforms)
        {
            var archive = ToolchainProvisioner.TerraformArchiveName(version, platform, architecture);

            var hash = HashiCorpReleases.SignedChecksum(archive, sums, signature, HashiCorpReleases.TrustedKeys);

            Assert.MatchesRegex(Sha256(), hash, $"terraform {version} lists {archive} without a SHA-256.");
        }
    }

    // Why: the same for OpenTofu, under OpenTofu's own signature.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.OpenTofuReleases), typeof(TestedToolchains))]
    public void EachTestedOpenTofu_IsPublishedForEveryPlatform_UnderOpenTofusSignature(string version)
    {
        var sums = TestedToolchains.Recorded(TestedToolchains.OpenTofuSums(version));
        var signature = TestedToolchains.Recorded($"{TestedToolchains.OpenTofuSums(version)}.gpgsig");

        foreach (var (platform, architecture) in TestedToolchains.Platforms)
        {
            var archive = ToolchainProvisioner.OpenTofuArchiveName(version, platform, architecture);

            var hash = OpenTofuReleases.SignedChecksum(archive, sums, signature, OpenTofuReleases.TrustedKeys);

            Assert.MatchesRegex(Sha256(), hash, $"tofu {version} lists {archive} without a SHA-256.");
        }
    }

    // Why: the same for Helm, whose archive name changes shape by platform — a zip on Windows, a tarball elsewhere,
    // and a `v` the pin may or may not carry.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.HelmReleases), typeof(TestedToolchains))]
    public void EachTestedHelm_IsPublishedForEveryPlatform(string version)
    {
        var listed = Listed(TestedToolchains.Recorded(TestedToolchains.HelmSums(version)));

        foreach (var (platform, architecture) in TestedToolchains.Platforms)
        {
            foreach (var pin in new[] { version, $"v{version}" })
            {
                var archive = ToolchainProvisioner.HelmArchiveName(pin, platform, architecture);

                Assert.IsTrue(listed.TryGetValue(archive, out var hash), $"helm {version}'s checksums do not list {archive}.");
                Assert.MatchesRegex(Sha256(), hash);
            }
        }
    }

    // Why: the table is what an operator reads to choose a version, and it said nothing true for a year before it
    // existed. Every release tested is in it, and the Worker's defaults are named as the defaults.
    [TestMethod]
    public void TheCompatibilityTable_NamesEveryTestedRelease_AndTheDefaults()
    {
        var table = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "compatibility.md"));

        foreach (var (tool, versions) in new[]
                 {
                     ("Terraform", TestedToolchains.Terraform), ("OpenTofu", TestedToolchains.OpenTofu), ("Helm", TestedToolchains.Helm)
                 })
        {
            var row = table.Split('\n').SingleOrDefault(line => line.StartsWith($"| {tool} ", StringComparison.Ordinal));
            Assert.IsNotNull(row, $"docs/compatibility.md has no {tool} row.");

            var tested = row.Split('|')[2];
            foreach (var version in versions)
                Assert.Contains($"`{version}`", tested, $"The {tool} row does not name {version} as tested.");

            Assert.Contains($"**`{versions[0]}`**", tested, $"The {tool} row does not mark the Worker's default, {versions[0]}.");
        }
    }

    /// <summary>A checksum file's lines, archive name to hash.</summary>
    private static Dictionary<string, string> Listed(byte[] sums) =>
        Encoding.UTF8.GetString(sums)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(parts => parts[1], parts => parts[0], StringComparer.Ordinal);

    /// <summary>Found rather than counted up to, so moving a test project cannot point this at the wrong file.</summary>
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Lembos.slnx was not found above the test directory.");
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256();
}
