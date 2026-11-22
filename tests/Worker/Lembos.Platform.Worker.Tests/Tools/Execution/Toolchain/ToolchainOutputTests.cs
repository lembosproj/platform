using System.Diagnostics;
using System.Text.Json;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution.Toolchain;

/// <summary>
/// What each tested Terraform, OpenTofu and Helm prints, read the way the executors read it.
/// </summary>
/// <remarks>
/// The executors run a binary they do not ship, and read its exit codes, its JSON and — for a held state lock — its
/// prose. Every other test of those readers holds a recording of one release's output; these run each release the
/// platform is tested with through the executor's own command wrappers (<c>TerraformCli</c>, <c>HelmCli</c>) and hand
/// what comes back to the executor's own parsers, so a release that changes its output fails here and not in a run.
/// <para>
/// Nothing here reaches a cloud or a cluster: Terraform's built-in <c>terraform_data</c> and a local backend, and a
/// chart rendered with <c>helm template</c>, which is the half of a rollout the platform reads.
/// </para>
/// </remarks>
[TestClass]
[TestCategory("Toolchain")]
[OnlineToolchain]
public class ToolchainOutputTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string Module = """
        resource "terraform_data" "marker" {
          input = "lembos"
        }

        output "cluster_name" {
          value = terraform_data.marker.output
        }

        output "kubeconfig" {
          value     = "not a real kubeconfig"
          sensitive = true
        }

        output "node_groups" {
          value = ["a", "b"]
        }
        """;

    // Why: the run's whole decision rests on these — 2 from `plan -detailed-exitcode` is "something to apply", 0 is
    // "nothing" and skips the approval; the saved plan's `show -json` is what the run records; `output -json` is what
    // the platform resolves outputs from, and its `sensitive` flag is what keeps a kubeconfig off a shared screen.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.ModuleReleases), typeof(TestedToolchains))]
    public async Task EachTestedModuleTool_PlansAppliesAndReports_AsTheExecutorReadsIt(string tool, string version)
    {
        var (terraform, directory) = await ModuleWorkspaceAsync(tool, version, Module);

        var planned = await terraform.PlanAsync(directory, "tfplan", NoEnvironment, ct: TestContext.CancellationToken);
        Assert.IsTrue(planned.HasChanges, $"{tool} {version} planned with exit code {planned.ExitCode}:\n{planned.Transcript}");

        var shown = await terraform.ShowPlanAsync(directory, "tfplan", NoEnvironment, TestContext.CancellationToken);
        using (var plan = JsonDocument.Parse(shown.Output))
        {
            Assert.StartsWith("1.", plan.RootElement.GetProperty("format_version").GetString()!);
            Assert.AreEqual(
                "terraform_data",
                plan.RootElement.GetProperty("resource_changes")[0].GetProperty("type").GetString());
        }

        var (applied, _) = await terraform.ApplyAsync(directory, "tfplan", NoEnvironment, ct: TestContext.CancellationToken);
        Assert.IsTrue(applied.Succeeded, applied.Transcript);
        // Applied with -json, the output a reader is shown is each event's own line, not the events.
        Assert.Contains("Apply complete!", applied.Output, applied.Output);
        Assert.DoesNotContain("\"@level\"", applied.Output, applied.Output);

        var outputs = await terraform.OutputAsync(directory, NoEnvironment, TestContext.CancellationToken);
        Assert.IsTrue(outputs.Succeeded, outputs.Transcript);

        using (var flat = JsonDocument.Parse(TerraformOutputReader.Flatten(outputs.Output)))
        {
            Assert.AreEqual("lembos", flat.RootElement.GetProperty("cluster_name").GetString());
            Assert.AreEqual(2, flat.RootElement.GetProperty("node_groups").GetArrayLength());
        }

        CollectionAssert.AreEqual(
            new[] { "kubeconfig" }, TerraformOutputReader.SensitiveNames(outputs.Output).ToArray());

        var again = await terraform.PlanAsync(directory, "tfplan", NoEnvironment, ct: TestContext.CancellationToken);
        Assert.IsTrue(again.Succeeded && !again.HasChanges, $"{tool} {version} replanned with exit code {again.ExitCode}.");
    }

    // Why: a held lock is the one failure the executor reads from Terraform's prose rather than a document, so it is
    // the one most likely to change under a release — and the one whose report tells a person which lock to release.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.ModuleReleases), typeof(TestedToolchains))]
    public async Task EachTestedModuleTool_ReportsAHeldLock_AsTheExecutorReadsIt(string tool, string version)
    {
        var (terraform, directory) = await ModuleWorkspaceAsync(tool, version, """
            resource "terraform_data" "slow" {
              provisioner "local-exec" {
                command = "sleep 20"
              }
            }
            """);

        var planned = await terraform.PlanAsync(directory, "tfplan", NoEnvironment, ct: TestContext.CancellationToken);
        Assert.IsTrue(planned.HasChanges, planned.Transcript);

        var holding = terraform.ApplyAsync(directory, "tfplan", NoEnvironment, ct: TestContext.CancellationToken);

        var lockFile = Path.Combine(directory, ".terraform.tfstate.lock.info");
        var waited = Stopwatch.StartNew();
        while (!File.Exists(lockFile) && waited.Elapsed < TimeSpan.FromSeconds(15))
            await Task.Delay(100, TestContext.CancellationToken);

        Assert.IsTrue(File.Exists(lockFile), $"{tool} {version} took no lock while applying.");

        var refused = await terraform.PlanAsync(directory, "second", NoEnvironment, ct: TestContext.CancellationToken);

        Assert.IsFalse(refused.Succeeded, "A plan ran over a lock another apply held.");

        var held = TerraformLockReport.From(refused.Transcript);
        Assert.IsNotNull(held, $"{tool} {version}'s lock report was not read:\n{refused.Transcript}");
        Assert.IsFalse(string.IsNullOrWhiteSpace(held.Id), "The lock was read without the id a person releases it by.");
        Assert.AreEqual("OperationTypeApply", held.Operation);

        Assert.IsTrue((await holding).Result.Succeeded, "The apply holding the lock failed.");
    }

    // Why: `helm template` is what the platform diffs against what is installed and what an approver reads. The
    // diff takes Helm's rendering order as stable — two renders of the same values must compare equal, or every
    // rollout would read as a change.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.HelmReleases), typeof(TestedToolchains))]
    public async Task EachTestedHelm_RendersAChart_AsTheExecutorReadsIt(string version)
    {
        var helm = new HelmCli(
            await ToolchainProvisionerTests.Provisioner().HelmAsync(version, TestContext.CancellationToken),
            version, TimeSpan.FromSeconds(30), NullLogger<HelmCli>.Instance);

        var directory = Workspace("helm", version);
        var chart = Path.Combine(directory, "chart");
        System.IO.Directory.CreateDirectory(Path.Combine(chart, "templates"));
        File.WriteAllText(Path.Combine(chart, "Chart.yaml"), "apiVersion: v2\nname: probe\nversion: 0.1.0\n");
        File.WriteAllText(Path.Combine(chart, "templates", "settings.yaml"), """
            apiVersion: v1
            kind: ConfigMap
            metadata:
              name: {{ .Release.Name }}-settings
            data:
              greeting: {{ .Values.greeting | quote }}
            """);

        async Task<string> RenderAsync(string greeting)
        {
            var values = Path.Combine(directory, "values.yaml");
            File.WriteAllText(values, $"greeting: {greeting}\n");

            var rendered = await helm.TemplateAsync(
                directory, "probe", chart, "probes", values, HelmEnvironment(directory), ct: TestContext.CancellationToken);

            Assert.IsTrue(rendered.Succeeded, rendered.Transcript);
            return rendered.Output;
        }

        var first = await RenderAsync("hello");

        var install = ManifestDiffResolver.Between(string.Empty, first);
        Assert.IsTrue(install.HasChanges);
        Assert.Contains("probe-settings", install.Transcript);

        Assert.IsFalse(
            ManifestDiffResolver.Between(first, await RenderAsync("hello")).HasChanges,
            $"helm {version} renders the same chart differently twice.");

        var changed = ManifestDiffResolver.Between(first, await RenderAsync("goodbye"));
        Assert.IsTrue(changed.HasChanges);
        Assert.Contains("goodbye", changed.Transcript);
    }

    // Why: the executor picks the flags that roll a failed upgrade back and that keep helm applying client-side by the
    // major version; a release that dropped or renamed one would fail every rollout, or every recovery, on an unknown
    // flag.
    [TestMethod]
    [DynamicData(nameof(TestedToolchains.HelmReleases), typeof(TestedToolchains))]
    public async Task EachTestedHelm_KnowsEveryFlagTheExecutorPasses(string version)
    {
        var executable = await ToolchainProvisionerTests.Provisioner().HelmAsync(version, TestContext.CancellationToken);

        async Task<string> HelpAsync(string command)
        {
            using var process = Process.Start(new ProcessStartInfo(executable, $"{command} --help") { RedirectStandardOutput = true })!;
            var help = await process.StandardOutput.ReadToEndAsync(TestContext.CancellationToken);
            await process.WaitForExitAsync(TestContext.CancellationToken);
            return help;
        }

        var upgrade = await HelpAsync("upgrade");
        var rollback = await HelpAsync("rollback");

        Assert.Contains(HelmCli.RollbackFlagFor(version), upgrade);

        foreach (var flag in HelmCli.ApplyFlagsFor(version).Select(flag => flag.Split('=')[0]))
        {
            Assert.Contains(flag, upgrade, $"helm {version}'s upgrade does not know {flag}.");
            Assert.Contains(flag, rollback, $"helm {version}'s rollback does not know {flag}.");
        }
    }

    private static readonly IReadOnlyDictionary<string, string> NoEnvironment = new Dictionary<string, string>();

    /// <summary>A fresh directory holding <paramref name="module"/>, initialised by the tested binary.</summary>
    private async Task<(TerraformCli Terraform, string Directory)> ModuleWorkspaceAsync(string tool, string version, string module)
    {
        var provisioner = ToolchainProvisionerTests.Provisioner();
        var executable = tool == "tofu"
            ? await provisioner.OpenTofuAsync(version, TestContext.CancellationToken)
            : await provisioner.TerraformAsync(version, TestContext.CancellationToken);

        var terraform = new TerraformCli(
            executable,
            Workspace($"{tool}-plugins", version),
            TimeSpan.FromSeconds(30),
            NullLogger<TerraformCli>.Instance);

        var directory = Workspace(tool, version);
        File.WriteAllText(Path.Combine(directory, "main.tf"), module);

        var initialised = await terraform.InitAsync(directory, [], NoEnvironment, ct: TestContext.CancellationToken);
        Assert.IsTrue(initialised.Succeeded, initialised.Transcript);

        return (terraform, directory);
    }

    /// <summary>Helm's own state kept beside the chart, rather than in whoever runs the tests' home directory.</summary>
    private static Dictionary<string, string> HelmEnvironment(string directory) => new()
    {
        ["HELM_CACHE_HOME"] = Path.Combine(directory, ".cache"),
        ["HELM_CONFIG_HOME"] = Path.Combine(directory, ".config"),
        ["HELM_DATA_HOME"] = Path.Combine(directory, ".data")
    };

    private static string Workspace(string tool, string version)
    {
        var directory = Path.Combine(Path.GetTempPath(), "lembos-toolchain-output", $"{tool}-{version}-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(directory);
        return directory;
    }
}
