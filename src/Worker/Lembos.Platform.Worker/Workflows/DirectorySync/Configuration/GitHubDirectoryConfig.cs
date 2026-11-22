using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>The GitHub organisations this platform reads its roster from (ADR010).</summary>
public sealed class GitHubDirectoryConfig : IValidatableConfig
{
    public const string SectionName = "Directory:GitHub";

    public bool Enabled { get; set; }

    /// <summary>
    /// The organisations whose membership defines who works here, comma-separated (<c>platform:directory:group</c>).
    /// </summary>
    /// <remarks>
    /// <b>Membership of any listed organisation grants a platform account.</b> A public organisation that accepts
    /// outside contributors would give accounts to strangers.
    /// </remarks>
    public string Organization { get; set; } = string.Empty;

    public IReadOnlyList<string> Organizations =>
        [.. Organization.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public IEnumerable<string> Validate()
    {
        if (!Enabled)
            yield break;

        if (string.IsNullOrWhiteSpace(Organization))
            yield return $"{SectionName}:Organization is empty, so there is no roster to read.";
    }
}
