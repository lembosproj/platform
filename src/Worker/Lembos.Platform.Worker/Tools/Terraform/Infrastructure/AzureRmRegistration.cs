using System.Text.RegularExpressions;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// The environment variable that stops the <c>azurerm</c> provider from registering Azure resource providers, for the
/// release that init installed.
/// </summary>
/// <remarks>
/// <b>A run never registers a resource provider</b> (ADR011). Registering one changes the whole subscription, and a
/// principal scoped to a resource group may not do it, so the provider's attempt fails the plan. Which resource providers
/// a subscription has is its operator's to decide. Each major release reads a different setting: 3.x registers unless
/// <c>ARM_SKIP_PROVIDER_REGISTRATION</c> is set, and 4.x registers its legacy set unless
/// <c>ARM_RESOURCE_PROVIDER_REGISTRATIONS</c> is <c>none</c>. 4.x refuses to start when it is given both, and 3.x does
/// not know the second one. So the setting is chosen from the release that init installed, never set for every release.
/// From 5.0 the provider registers nothing unless it is asked to.
/// </remarks>
internal static partial class AzureRmRegistration
{
    /// <summary>The setting for the <c>azurerm</c> release in a lock file, or null when none needs one.</summary>
    public static KeyValuePair<string, string>? Setting(string lockFile) =>
        InstalledVersion(lockFile)?.Major switch
        {
            null => null,
            < 4 => new("ARM_SKIP_PROVIDER_REGISTRATION", "true"),
            4 => new("ARM_RESOURCE_PROVIDER_REGISTRATIONS", "none"),
            _ => null
        };

    /// <summary>The <c>azurerm</c> release a lock file records, from Terraform's registry or OpenTofu's.</summary>
    internal static Version? InstalledVersion(string lockFile)
    {
        var match = AzureRmEntry().Match(lockFile);
        return match.Success && Version.TryParse(match.Groups["version"].Value, out var version) ? version : null;
    }

    [GeneratedRegex(
        """provider\s+"registry\.(?:terraform\.io|opentofu\.org)/hashicorp/azurerm"\s*\{[^}]*?version\s*=\s*"(?<version>\d+\.\d+\.\d+)""",
        RegexOptions.IgnoreCase)]
    private static partial Regex AzureRmEntry();
}
