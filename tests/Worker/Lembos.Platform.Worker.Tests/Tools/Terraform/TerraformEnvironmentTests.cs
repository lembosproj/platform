using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Terraform;

/// <summary>
/// What every terraform the Worker starts is told about the shared provider cache.
/// </summary>
/// <remarks>
/// Against a stand-in that prints its environment rather than a real terraform: what is under test is what the
/// process is given, and a real one would have to fetch a provider to show what it did with it.
/// </remarks>
[TestClass]
public class TerraformEnvironmentTests
{
    public TestContext TestContext { get; set; } = null!;

    private string _directory = null!;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "lembos-terraform-environment", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    /// <summary>A "terraform" that prints the environment it was started with.</summary>
    private string PrintingEnvironment()
    {
        var path = Path.Combine(_directory, "terraform");
        File.WriteAllText(path, "#!/bin/sh\nenv\n");

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        return path;
    }

    // Why: every workspace is written from scratch, with no lock file, and without this terraform takes nothing
    // from the cache: each init fetched the provider again and wrote it over the cached copy in place, under any
    // run executing it, whose apply then failed its handshake — "Failed to read any lines from plugin's stdout".
    [TestMethod]
    public async Task Init_UsesWhatTheCacheHolds_RatherThanFetchingItAgain()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("The stand-in terraform is a shell script.");

        // Given
        var cache = Path.Combine(_directory, "providers");
        var terraform = new TerraformCli(
            PrintingEnvironment(), cache, TimeSpan.FromSeconds(5), NullLogger<TerraformCli>.Instance);

        // When
        var initialised = await terraform.InitAsync(
            _directory, [], new Dictionary<string, string>(), ct: TestContext.CancellationToken);

        // Then
        Assert.Contains("TF_PLUGIN_CACHE_MAY_BREAK_DEPENDENCY_LOCK_FILE=1", initialised.Output);
        Assert.Contains($"TF_PLUGIN_CACHE_DIR={cache}", initialised.Output);
    }
}
