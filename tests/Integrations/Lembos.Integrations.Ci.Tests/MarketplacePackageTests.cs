using System.Runtime.Versioning;
using System.Text.Json;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>
/// What build-marketplace-packages.sh writes for each marketplace: the release each package names, and the files its
/// marketplace refuses a package without.
/// </summary>
/// <remarks>
/// The wrappers' inputs are held to the program's in WrapperMetadataTests and AzureDevOpsTaskTests; these tests hold
/// the packaging, which no marketplace checks until the day a release is published.
/// </remarks>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class MarketplacePackageTests
{
    private static string Package(string marketplace) => Path.Combine(MarketplacePackages.Directory, marketplace);

    // Why: the Marketplace copy is used as @v1 as well as at its full tag. Left reading the ref it is used at, @v1
    // names no release, and every workflow on the major tag fails before it publishes anything.
    [TestMethod]
    public void TheAction_NamesItsReleaseWhateverRefItIsUsedAt()
    {
        var action = File.ReadAllText(Path.Combine(Package("github"), "action.yml"));

        Assert.Contains($"LEMBOS_CI_VERSION: v{MarketplacePackages.Version}", action);
        Assert.DoesNotContain("github.action_ref", action);
    }

    // Why: the Marketplace lists one action per repository, so its copy must be the action for every command; the
    // single-command action published there would need a repository and a listing for each command after it.
    [TestMethod]
    public void TheMarketplacesAction_IsTheOneForEveryCommand()
    {
        var action = File.ReadAllText(Path.Combine(Package("github"), "action.yml"));

        Assert.StartsWith("name: Lembos CI\n", action);
        Assert.Contains("\n  command:\n", action);
    }

    // Why: the Marketplace refuses to list an action whose description is 125 characters or longer, and it says so
    // only on the release page, after the release is published.
    [TestMethod]
    public void TheActionsDescription_IsShortEnoughToList()
    {
        var lines = File.ReadAllLines(Path.Combine(Package("github"), "action.yml"));
        var start = Array.IndexOf(lines, "description: >-") + 1;
        var description = string.Join(' ', lines.Skip(start).TakeWhile(line => line.StartsWith("  ")).Select(line => line.Trim()));

        Assert.IsGreaterThan(0, start, "The description is a folded block, as this test reads it.");
        Assert.IsLessThan(125, description.Length, description);
    }

    [TestMethod]
    public void TheActionsRepository_HoldsOneActionAtItsRoot()
    {
        var github = Package("github");

        CollectionAssert.AreEquivalent(
            new[] { "action.yml", "fetch-ci.sh", "LICENSE", "README.md" },
            Directory.GetFiles(github).Select(Path.GetFileName).ToList());
        Assert.AreEqual(
            File.ReadAllText(Path.Combine(MarketplacePackages.RepositoryRoot(), "src", "Integrations", "fetch-ci.sh")),
            File.ReadAllText(Path.Combine(github, "fetch-ci.sh")));
        Assert.IsTrue(
            File.GetUnixFileMode(Path.Combine(github, "fetch-ci.sh")).HasFlag(UnixFileMode.UserExecute),
            "The action runs fetch-ci.sh directly, so it must stay executable.");
    }

    // Why: the catalog publishes a version only from a project with a README.md and a template under templates/,
    // and its own pipeline tests the component by the template's file name; a rename on one side would leave the
    // release job with nothing to release.
    [TestMethod]
    public void TheComponentProject_HasWhatTheCatalogRequires()
    {
        var gitlab = Package("gitlab");

        foreach (var file in new[] { "README.md", "LICENSE.md", ".gitlab-ci.yml", Path.Combine("templates", "publish-artifact.yml"), Path.Combine("templates", "refresh-documentation.yml") })
            Assert.IsTrue(File.Exists(Path.Combine(gitlab, file)), $"The component project has no {file}.");

        var pipeline = File.ReadAllText(Path.Combine(gitlab, ".gitlab-ci.yml"));
        foreach (var command in PipelineCommands.All)
            Assert.Contains($"$CI_SERVER_FQDN/$CI_PROJECT_PATH/{command}@$CI_COMMIT_SHA", pipeline);
        Assert.Contains("release:", pipeline);
    }

    [TestMethod]
    [DataRow("PublishArtifact")]
    [DataRow("RefreshDocumentation")]
    public void TheExtensionAndItsTasks_CarryTheReleaseAsTheirVersion(string name)
    {
        var azure = Package("azure-devops");

        using var extension = JsonDocument.Parse(File.ReadAllText(Path.Combine(azure, "vss-extension.json")));
        using var task = JsonDocument.Parse(File.ReadAllText(Path.Combine(azure, name, "task.json")));
        var version = task.RootElement.GetProperty("version");

        Assert.AreEqual(MarketplacePackages.Version, extension.RootElement.GetProperty("version").GetString());
        Assert.AreEqual(
            MarketplacePackages.Version,
            $"{version.GetProperty("Major")}.{version.GetProperty("Minor")}.{version.GetProperty("Patch")}");
    }

    // Why: tfx packages whatever "files" names and stops at nothing else. A task folder renamed without its
    // contribution publishes an extension whose task Azure Pipelines cannot find.
    [TestMethod]
    public void EveryTaskTheExtensionContributes_IsInIt()
    {
        var azure = Package("azure-devops");
        using var extension = JsonDocument.Parse(File.ReadAllText(Path.Combine(azure, "vss-extension.json")));
        var root = extension.RootElement;

        var files = root.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()!).ToList();
        foreach (var file in files)
            Assert.IsTrue(File.Exists(Path.Combine(azure, file)) || Directory.Exists(Path.Combine(azure, file)), $"'{file}' is not in the extension.");

        foreach (var contribution in root.GetProperty("contributions").EnumerateArray())
        {
            var folder = contribution.GetProperty("properties").GetProperty("name").GetString()!;
            CollectionAssert.Contains(files, folder);
            Assert.IsTrue(File.Exists(Path.Combine(azure, folder, "task.json")), $"{folder} has no task.json.");
            Assert.IsTrue(File.Exists(Path.Combine(azure, folder, "index.js")), $"{folder} has no code to run.");
        }

        Assert.IsTrue(File.Exists(Path.Combine(azure, root.GetProperty("icons").GetProperty("default").GetString()!)));
    }

    // Why: Azure DevOps takes only numbers as a version, and a release candidate is not for a marketplace; refused
    // here, the release fails before anything is pushed to one of the three.
    [TestMethod]
    public void APreRelease_IsRefused()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("The script runs under bash, which a Windows test host is not given.");

        var (exitCode, error, _) = MarketplacePackages.Build("1.0.0-rc.1");

        Assert.AreEqual(2, exitCode);
        StringAssert.Contains(error, "Usage:");
    }
}
