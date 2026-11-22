using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>A GitLab group, read as the directory: its members, inherited and invited ones included (ADR010).</summary>
public sealed class GitLabDirectoryConfig : IValidatableConfig
{
    public const string SectionName = "Directory:GitLab";

    public bool Enabled { get; set; }

    /// <summary>
    /// The instance: gitlab.com, or a self-managed one. It is the sign-in entry's own, so the directory and the sign-in
    /// read the same users.
    /// </summary>
    public Uri Url { get; set; } = new("https://gitlab.com");

    /// <summary>The group whose members are the roster: its full path, or its numeric id.</summary>
    public string Group { get; set; } = string.Empty;


    public IEnumerable<string> Validate()
    {
        if (!Enabled)
            yield break;

        if (string.IsNullOrWhiteSpace(Group))
            yield return $"{SectionName}:Group is empty, so there is no roster to read.";

    }
}
