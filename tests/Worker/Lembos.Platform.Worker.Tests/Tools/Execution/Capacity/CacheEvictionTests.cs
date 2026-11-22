using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution.Capacity;

/// <summary>
/// The two caches bounded by age (ADR012): what no run has used for the retention goes, what one has stays.
/// </summary>
[TestClass]
public class CacheEvictionTests
{
    private static readonly DateTime Now = new(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc);

    private string _root = null!;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "lembos-eviction-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup() => System.IO.Directory.Delete(_root, recursive: true);

    private static string Provider(string cache, string version, DateTime lastUse)
    {
        var platform = Path.Combine(cache, "registry.terraform.io", "hashicorp", "null", version, "darwin_arm64");
        System.IO.Directory.CreateDirectory(platform);
        File.WriteAllText(Path.Combine(platform, "terraform-provider-null"), "binary");
        System.IO.Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(platform)!, lastUse);
        return platform;
    }

    // Why: a version untouched for the retention is what fills a volume over months; one used last week is
    // what the next run links in seconds. Empty parents go too, or the tree keeps every name it ever held.
    [TestMethod]
    public async Task ProviderVersions_UnusedForTheRetention_AreEvicted_AndUsedOnesKept()
    {
        var cache = Path.Combine(_root, "plugins");
        Provider(cache, "3.2.1", Now.AddDays(-40));
        var kept = Provider(cache, "3.2.2", Now.AddDays(-7));

        var removed = await PluginCacheLock.EvictUnusedAsync(
            cache, TimeSpan.FromDays(30), NullLogger.Instance, CancellationToken.None, Now);

        Assert.AreEqual(1, removed);
        Assert.IsFalse(System.IO.Directory.Exists(Path.Combine(cache, "registry.terraform.io", "hashicorp", "null", "3.2.1")));
        Assert.IsTrue(System.IO.Directory.Exists(kept));
    }

    [TestMethod]
    public async Task AnEmptiedProviderTree_LeavesNoEmptyParents()
    {
        var cache = Path.Combine(_root, "plugins");
        Provider(cache, "3.2.1", Now.AddDays(-40));

        await PluginCacheLock.EvictUnusedAsync(cache, TimeSpan.FromDays(30), NullLogger.Instance, CancellationToken.None, Now);

        Assert.IsFalse(System.IO.Directory.Exists(Path.Combine(cache, "registry.terraform.io")));
        Assert.IsTrue(System.IO.Directory.Exists(cache));
    }

    // Why: use is the only signal the sweeper has, and init is the only moment that knows which versions a
    // run linked. A link that is not followed back to the cache leaves the entry aging while in daily use.
    [TestMethod]
    public void AnInit_MarksTheProvidersItLinked_AsUsedNow()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("Creating a symbolic link needs a privilege the test runner may not hold on Windows.");

        var cache = Path.Combine(_root, "plugins");
        var platform = Provider(cache, "3.2.1", Now.AddDays(-40));
        var version = Path.GetDirectoryName(platform)!;

        var workspace = Path.Combine(_root, "run", "root");
        var linkParent = Path.Combine(workspace, ".terraform", "providers", "registry.terraform.io", "hashicorp", "null", "3.2.1");
        System.IO.Directory.CreateDirectory(linkParent);
        System.IO.Directory.CreateSymbolicLink(Path.Combine(linkParent, "darwin_arm64"), platform);

        var touched = PluginCacheLock.TouchLinkedProviders(workspace, cache, NullLogger.Instance, Now);

        Assert.AreEqual(1, touched);
        Assert.AreEqual(Now, System.IO.Directory.GetLastWriteTimeUtc(version));
    }

    // Why: a pinned tool is kept while blueprints pin it and dropped once none has for a month; a run that
    // takes it marks it, so "used" is "taken by a run", not "downloaded once".
    [TestMethod]
    public async Task ToolVersions_UnusedForTheRetention_AreEvicted()
    {
        var toolchain = Path.Combine(_root, "toolchain");
        var stale = Path.Combine(toolchain, "terraform", "1.5.7");
        var fresh = Path.Combine(toolchain, "helm", "3.16.2");
        System.IO.Directory.CreateDirectory(stale);
        System.IO.Directory.CreateDirectory(fresh);
        File.WriteAllText(Path.Combine(stale, "terraform"), "binary");
        System.IO.Directory.SetLastWriteTimeUtc(stale, Now.AddDays(-45));
        System.IO.Directory.SetLastWriteTimeUtc(fresh, Now.AddDays(-1));

        var provisioner = new ToolchainProvisioner(
            new HttpClient(),
            new WorkspaceConfig { ToolchainDirectory = toolchain },
            NullLogger<ToolchainProvisioner>.Instance);

        var removed = await provisioner.EvictUnusedAsync(TimeSpan.FromDays(30), CancellationToken.None, Now);

        Assert.AreEqual(1, removed);
        Assert.IsFalse(System.IO.Directory.Exists(stale));
        Assert.IsTrue(System.IO.Directory.Exists(fresh));
    }

    // Why: taking a cached binary is the use that keeps it; without the mark, a tool pinned by every
    // blueprint would be evicted a month after it was downloaded and fetched again mid-day.
    [TestMethod]
    public async Task TakingACachedTool_MarksItUsed()
    {
        var toolchain = Path.Combine(_root, "toolchain");
        var version = Path.Combine(toolchain, "terraform", "1.9.5");
        System.IO.Directory.CreateDirectory(version);
        await File.WriteAllTextAsync(Path.Combine(version, OperatingSystem.IsWindows() ? "terraform.exe" : "terraform"), "binary", TestContext.CancellationToken);
        System.IO.Directory.SetLastWriteTimeUtc(version, Now.AddDays(-45));

        var provisioner = new ToolchainProvisioner(
            new HttpClient(),
            new WorkspaceConfig { ToolchainDirectory = toolchain },
            NullLogger<ToolchainProvisioner>.Instance);

        await provisioner.TerraformAsync("1.9.5", CancellationToken.None);

        Assert.IsGreaterThan(Now.AddDays(-1), System.IO.Directory.GetLastWriteTimeUtc(version));
    }

    public TestContext TestContext { get; set; }
}
