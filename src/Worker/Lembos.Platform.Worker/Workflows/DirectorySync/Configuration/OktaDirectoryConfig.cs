using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>An Okta group, read as the directory through Okta's management API (ADR010).</summary>
public sealed class OktaDirectoryConfig : IValidatableConfig
{
    public const string SectionName = "Directory:Okta";

    public bool Enabled { get; set; }

    /// <summary>
    /// The sign-in entry's URL: the org, or one of its authorization servers. The API is the org's, so only its
    /// scheme and host are used.
    /// </summary>
    public Uri? Url { get; set; }

    /// <summary>The name of the group whose members are the roster, as Okta's groups claim carries it.</summary>
    public string Group { get; set; } = string.Empty;


    public IEnumerable<string> Validate()
    {
        if (!Enabled)
            yield break;

        if (Url is not { IsAbsoluteUri: true })
            yield return $"{SectionName}:Url is empty. It is the Okta org's address, as the sign-in entry has it.";

        if (string.IsNullOrWhiteSpace(Group))
            yield return $"{SectionName}:Group is empty, so there is no roster to read.";

    }
}
