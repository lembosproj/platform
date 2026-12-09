using System.Diagnostics;
using System.Runtime.Versioning;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>
/// fetch-ci.sh against a stand-in registry: which file each CI system's way of naming its platform gets, and that a
/// download is held to the digest the release recorded.
/// </summary>
/// <remarks>
/// Driven through bash with the script every wrapper downloads, rather than a restatement of its table here: what
/// the wrappers rely on is the script's own reading of the environment their CI system gives it. uname is a stand-in
/// too, so a case that names no platform is decided by the test and not by the machine running it.
/// </remarks>
[TestClass]
[UnsupportedOSPlatform("windows")]
public sealed class FetchCiScriptTests
{
    private static readonly string Script = Path.Combine(AppContext.BaseDirectory, "Integrations", "fetch-ci.sh");

    // Set by the CI systems the script reads, and so by whatever runs these tests; each case sets its own.
    private static readonly string[] Inherited =
    [
        "GITHUB_ACTIONS", "GITHUB_ACTION_REF", "RUNNER_OS", "RUNNER_ARCH", "RUNNER_TOOL_CACHE", "TF_BUILD"
    ];

    private static void SkipOnWindows()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("The script runs under bash, which a Windows test host is not given.");
    }

    [TestMethod]
    [DataRow("RUNNER_OS=Linux RUNNER_ARCH=X64", "lembos-ci-linux-x64", DisplayName = "GitHub, Linux x64")]
    [DataRow("RUNNER_OS=Windows RUNNER_ARCH=ARM64", "lembos-ci-win-arm64.exe", DisplayName = "GitHub, Windows ARM64")]
    [DataRow("LEMBOS_CI_OS=Windows_NT LEMBOS_CI_ARCH=X64", "lembos-ci-win-x64.exe", DisplayName = "Azure Pipelines, Windows x64")]
    [DataRow("LEMBOS_CI_OS=Linux LEMBOS_CI_ARCH=ARM64", "lembos-ci-linux-arm64", DisplayName = "Azure Pipelines, Linux ARM64")]
    [DataRow("UNAME_S=Linux UNAME_M=x86_64", "lembos-ci-linux-x64", DisplayName = "GitLab, Linux x86_64")]
    [DataRow("UNAME_S=Linux UNAME_M=aarch64", "lembos-ci-linux-arm64", DisplayName = "GitLab, Linux aarch64")]
    [DataRow("UNAME_S=MINGW64_NT-10.0-26100 UNAME_M=x86_64", "lembos-ci-win-x64.exe", DisplayName = "Git Bash on Windows")]
    [DataRow("LEMBOS_CI_OS=Linux LEMBOS_CI_ARCH=X64 RUNNER_OS=Windows RUNNER_ARCH=ARM64", "lembos-ci-linux-x64",
        DisplayName = "A wrapper's own platform over GitHub's")]
    public async Task EachCiSystemsPlatform_GetsTheFileBuiltForIt(string platform, string file)
    {
        SkipOnWindows();

        // Given
        using var registry = new StandInRegistry();
        using var run = new ScriptRun(registry, platform);

        // When
        var result = await run.ExecuteAsync();

        // Then
        Assert.AreEqual(0, result.ExitCode, result.Error);
        var path = result.Output.Trim();
        Assert.AreEqual($"path={Path.Combine(run.Cache, "lembos-ci", "0.3.0", file)}", path);
        CollectionAssert.AreEqual(registry.Files[file], await File.ReadAllBytesAsync(path["path=".Length..]));
    }

    // Why: each wrapper surfaces the script's error by passing its stderr on. Written in the wrong dialect, the
    // reason a job failed is a line in a log nobody opens instead of an error on the run's summary.
    [TestMethod]
    [DataRow("GITHUB_ACTIONS=true", "::error title=Lembos::The program runs on Linux and Windows",
        DisplayName = "GitHub Actions")]
    [DataRow("TF_BUILD=True", "##vso[task.logissue type=error]The program runs on Linux and Windows",
        DisplayName = "Azure Pipelines")]
    [DataRow("GITLAB_CI=true", "Lembos: The program runs on Linux and Windows", DisplayName = "GitLab")]
    public async Task AnUnsupportedPlatform_FailsInTheCiSystemsOwnWords(string system, string error)
    {
        SkipOnWindows();

        // Given
        using var registry = new StandInRegistry();
        using var run = new ScriptRun(registry, $"{system} LEMBOS_CI_OS=macOS LEMBOS_CI_ARCH=ARM64");

        // When
        var result = await run.ExecuteAsync();

        // Then
        Assert.AreEqual(2, result.ExitCode);
        Assert.StartsWith(error, result.Error);
        StringAssert.Contains(result.Error, "this runner is macOS/ARM64");
        Assert.AreEqual(string.Empty, result.Output);
    }

    [TestMethod]
    public async Task AVersionThatIsNotAReleaseTag_IsRefused()
    {
        SkipOnWindows();

        // Given
        using var registry = new StandInRegistry();
        using var run = new ScriptRun(registry, "LEMBOS_CI_VERSION=main RUNNER_OS=Linux RUNNER_ARCH=X64");

        // When
        var result = await run.ExecuteAsync();

        // Then
        Assert.AreEqual(2, result.ExitCode);
        StringAssert.Contains(result.Error, "'main' names none");
        Assert.AreEqual(0, registry.Requests);
    }

    // Why: the digest is the only thing tying the file a job runs to the release it is pinned to. A download that
    // does not hash to it must never be left where the next step would run it.
    [TestMethod]
    public async Task ADownloadThatDoesNotMatchItsDigest_IsRefusedAndNotKept()
    {
        SkipOnWindows();

        // Given
        using var registry = new StandInRegistry { Tampered = true };
        using var run = new ScriptRun(registry, "RUNNER_OS=Linux RUNNER_ARCH=X64");

        // When
        var result = await run.ExecuteAsync();

        // Then
        Assert.AreEqual(2, result.ExitCode);
        StringAssert.Contains(result.Error, "does not match its digest");
        Assert.IsFalse(File.Exists(Path.Combine(run.Cache, "lembos-ci", "0.3.0", "lembos-ci-linux-x64")));
    }

    /// <summary>One run of the script, in a directory of its own, with a stand-in uname on its path.</summary>
    private sealed class ScriptRun : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("lembos-fetch-ci-").FullName;
        private readonly ProcessStartInfo _start = new("bash")
        {
            ArgumentList = { Script },
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        public ScriptRun(StandInRegistry registry, string variables)
        {
            var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
            var uname = Path.Combine(bin, "uname");
            File.WriteAllText(uname, "#!/bin/sh\ncase \"$1\" in -s) echo \"$UNAME_S\" ;; -m) echo \"$UNAME_M\" ;; esac\n");
            File.SetUnixFileMode(uname, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            foreach (var name in Inherited.Concat(_start.Environment.Keys.Where(key => key.StartsWith("LEMBOS_", StringComparison.Ordinal))).ToList())
                _start.Environment.Remove(name);

            _start.Environment["PATH"] = $"{bin}{Path.PathSeparator}{_start.Environment["PATH"]}";
            _start.Environment["RUNNER_TEMP"] = Cache;
            _start.Environment["LEMBOS_CI_REGISTRY"] = registry.Url;
            _start.Environment["LEMBOS_CI_VERSION"] = "v0.3.0";
            foreach (var pair in variables.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var (name, value) = (pair[..pair.IndexOf('=')], pair[(pair.IndexOf('=') + 1)..]);
                _start.Environment[name] = value;
            }
        }

        public string Cache => Path.Combine(_root, "cache");

        public async Task<(int ExitCode, string Output, string Error)> ExecuteAsync()
        {
            using var process = Process.Start(_start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output, await error);
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
