using System.Text.RegularExpressions;
using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Tools.Execution.Configuration;

/// <summary>
/// The Terraform, OpenTofu and Helm a tool step uses when its blueprint version names none.
/// </summary>
/// <remarks>
/// A blueprint pins its tool, and the fleet fetches exactly that version (<c>BlueprintTool.Version</c>, ADR012).
/// These settings apply only to a blueprint version that pins nothing, which publishing allows.
/// <para>
/// <b>Why these.</b> Each is the newest patch of a release line that its project still fixes, and each is tested
/// (<c>docs/compatibility.md</c> names the workflow that runs them). Terraform is one minor version behind its newest,
/// because the newest has not had its first patches yet. OpenTofu is on its newest line, at patch nine. Helm is on its
/// last 3.x line, which supports clusters up to 1.37 and has security fixes until February 2027. The executor applies
/// the same way under Helm 3 and 4 (ADR012). Helm 4's other changes, among them how <c>--wait</c> decides that a
/// rollout is ready, would change every blueprint without a pin, so that move is made as a separate change.
/// </para>
/// <para>
/// Moving one changes how every blueprint that names no version applies. For a module tool the change is permanent,
/// because an older build cannot read a state that a newer build has written (ADR012). So it is a change of its own.
/// It is made with that workflow passing on the new release, and the compatibility table and its recorded checksums
/// change with it.
/// </para>
/// <para>
/// Settings rather than constants, so that a fleet can move ahead of a platform release. They are checked here, so a
/// value that cannot name a release fails at startup rather than at the first step that needs it.
/// </para>
/// </remarks>
public sealed partial class ToolchainConfig : IValidatableConfig
{
    public const string SectionName = "Tools:Toolchain";

    /// <summary>The Terraform version used for a blueprint version that names none.</summary>
    public string TerraformVersion { get; set; } = "1.16.7";

    /// <summary>The OpenTofu version used for a blueprint version that names none.</summary>
    public string OpenTofuVersion { get; set; } = "1.13.9";

    /// <summary>The Helm version used for a blueprint version that names none.</summary>
    public string HelmVersion { get; set; } = "3.22.1";

    public IEnumerable<string> Validate()
    {
        if (!Release().IsMatch(TerraformVersion))
            yield return $"{SectionName}:TerraformVersion is '{TerraformVersion}'. It must name a release, such as 1.16.7.";

        if (!Release().IsMatch(OpenTofuVersion))
            yield return $"{SectionName}:OpenTofuVersion is '{OpenTofuVersion}'. It must name a release, such as 1.13.9.";

        if (!Release().IsMatch(HelmVersion))
            yield return $"{SectionName}:HelmVersion is '{HelmVersion}'. It must name a release, such as 3.22.1.";
    }

    /// <summary>
    /// A release as the projects number it. Helm's tags carry a <c>v</c>, and the fetch accepts a version with or
    /// without it.
    /// </summary>
    [GeneratedRegex(@"^v?\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$")]
    private static partial Regex Release();
}
