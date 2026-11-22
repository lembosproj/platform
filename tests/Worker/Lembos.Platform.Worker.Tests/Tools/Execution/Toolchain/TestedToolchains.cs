using Lembos.Platform.Worker.Tools.Execution.Configuration;

namespace Lembos.Platform.Worker.Tests.Tools.Execution.Toolchain;

/// <summary>
/// The Terraform, OpenTofu and Helm releases the platform is tested with: the Worker's defaults, and the newest of what
/// <c>docs/compatibility.md</c> says is expected to work.
/// </summary>
/// <remarks>
/// One list for the offline tests that check the recorded checksums, the online ones that fetch and run each
/// release, and the guard that holds the compatibility table to it — so a release added here is recorded, run and
/// documented in one change, or the build names what is missing.
/// <para>
/// Beside the defaults, which come first: the oldest and newest of the range the table expects. Terraform 1.9.5 and
/// Helm 3.16.2 were the defaults until they moved, and the seeded Northwind blueprints still pin them; Terraform
/// 1.17.0 and Helm 4.3.1 are the newest. OpenTofu's default, 1.13.9, is its newest, which the seeded Redis blueprint
/// pins; 1.11.14 is the oldest line OpenTofu still fixes.
/// </para>
/// </remarks>
public static class TestedToolchains
{
    private static readonly ToolchainConfig Defaults = new();

    public static IReadOnlyList<string> Terraform { get; } = [Defaults.TerraformVersion, "1.9.5", "1.17.0"];

    public static IReadOnlyList<string> OpenTofu { get; } = [Defaults.OpenTofuVersion, "1.11.14"];

    public static IReadOnlyList<string> Helm { get; } = [Defaults.HelmVersion, "3.16.2", "4.3.1"];

    /// <summary>Every platform a Worker runs on: the image's two, and a developer's machine under <c>aspire start</c>.</summary>
    public static IReadOnlyList<(string Platform, string Architecture)> Platforms { get; } =
        [("linux", "amd64"), ("linux", "arm64"), ("darwin", "amd64"), ("darwin", "arm64"), ("windows", "amd64")];

    public static IEnumerable<object[]> TerraformReleases => Terraform.Select(version => new object[] { version });

    public static IEnumerable<object[]> OpenTofuReleases => OpenTofu.Select(version => new object[] { version });

    /// <summary>Every tested module tool's release, by the binary that runs it: <c>terraform</c> or <c>tofu</c>.</summary>
    public static IEnumerable<object[]> ModuleReleases =>
        Terraform.Select(version => new object[] { "terraform", version })
            .Concat(OpenTofu.Select(version => new object[] { "tofu", version }));

    public static IEnumerable<object[]> HelmReleases => Helm.Select(version => new object[] { version });

    /// <summary>A release's checksum file as it was published, recorded under <c>Tools/Execution/Toolchain/Published</c>.</summary>
    public static byte[] Recorded(string fileName) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Tools", "Execution", "Toolchain", "Published", fileName));

    /// <summary>The checksum file Terraform publishes for <paramref name="version"/>, and HashiCorp's signature over it.</summary>
    public static string TerraformSums(string version) => $"terraform_{version}_SHA256SUMS";

    /// <summary>The checksum file OpenTofu publishes for <paramref name="version"/>, and its signature over it (<c>.gpgsig</c>).</summary>
    public static string OpenTofuSums(string version) => $"tofu_{version}_SHA256SUMS";

    /// <summary>
    /// Helm's checksums for <paramref name="version"/>, one line per platform in <see cref="Platforms"/>: Helm publishes
    /// one <c>.sha256sum</c> beside each archive rather than one file per release, so these are gathered into one.
    /// </summary>
    public static string HelmSums(string version) => $"helm-v{version.TrimStart('v')}_SHA256SUMS";
}

/// <summary>
/// Runs a test only where <c>LEMBOS_TOOLCHAIN_ONLINE</c> is 1 — the toolchain workflow, or a person asking for it.
/// </summary>
/// <remarks>
/// These fetch tens of megabytes from the release servers and run what they fetch, so an ordinary run of the suite
/// — CI on every pull request, a laptop offline — leaves them out by saying so rather than by coming back
/// inconclusive, which read as a pass. Where they do run, a release server that cannot be reached is a failure:
/// the workflow's result is what the compatibility table cites.
/// </remarks>
public sealed class OnlineToolchainAttribute : ConditionBaseAttribute
{
    public const string Variable = "LEMBOS_TOOLCHAIN_ONLINE";

    public OnlineToolchainAttribute()
        : base(ConditionMode.Include) =>
        IgnoreMessage =
            $"Fetches Terraform, OpenTofu and Helm from their release servers; set {Variable}=1 to run it, as the toolchain workflow does.";

    public override bool IsConditionMet => Environment.GetEnvironmentVariable(Variable) == "1";

    public override string GroupName => "Toolchain";
}
