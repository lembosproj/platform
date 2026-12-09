using System.Diagnostics;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>
/// What build-marketplace-packages.sh writes for one release, built once from the repository's own sources and read
/// by every test that checks a marketplace's copy.
/// </summary>
/// <remarks>
/// Run from the source tree rather than from copies beside the tests, because the script takes the repository's
/// LICENSE from two folders above itself, which a copy in the test output has no place for.
/// </remarks>
internal static class MarketplacePackages
{
    public const string Version = "1.2.3";

    private static readonly Lazy<string> Built = new(() => Build(Version).Directory);

    /// <summary>The output directory: github, gitlab and azure-devops below it.</summary>
    public static string Directory
    {
        get
        {
            if (OperatingSystem.IsWindows())
                Assert.Inconclusive("The script runs under bash, which a Windows test host is not given.");
            return Built.Value;
        }
    }

    public static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Lembos.slnx was not found above the test directory.");
    }

    public static (int ExitCode, string Error, string Directory) Build(string version)
    {
        var output = Path.Combine(System.IO.Directory.CreateTempSubdirectory("lembos-marketplace-").FullName, "packages");
        var start = new ProcessStartInfo("bash")
        {
            ArgumentList =
            {
                Path.Combine(RepositoryRoot(), "src", "Integrations", "build-marketplace-packages.sh"), version, output
            },
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        var result = (process.ExitCode, error.Result, output);

        if (version == Version && result.ExitCode != 0)
            throw new InvalidOperationException($"build-marketplace-packages.sh failed: {result.Item2}");
        return result;
    }
}
