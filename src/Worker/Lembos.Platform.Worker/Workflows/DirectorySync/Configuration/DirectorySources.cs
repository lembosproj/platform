namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>
/// The directories this worker can read, of which the platform's contract enables at most one (ADR010), and where in
/// its records a person's address and name are.
/// </summary>
internal sealed record DirectorySources(
    GitHubDirectoryConfig GitHub,
    GitLabDirectoryConfig GitLab,
    EntraDirectoryConfig Entra,
    OktaDirectoryConfig Okta,
    DirectoryAttributesConfig Attributes)
{
    public DirectorySources() : this(new GitHubDirectoryConfig(), new GitLabDirectoryConfig(), new EntraDirectoryConfig(), new OktaDirectoryConfig(), new DirectoryAttributesConfig())
    {
    }

    public IReadOnlyList<string> Enabled =>
    [
        .. new (string Name, bool On)[]
            {
                ("GitHub", GitHub.Enabled), ("GitLab", GitLab.Enabled), ("Entra", Entra.Enabled), ("Okta", Okta.Enabled)
            }
            .Where(directory => directory.On)
            .Select(directory => directory.Name)
    ];
}
