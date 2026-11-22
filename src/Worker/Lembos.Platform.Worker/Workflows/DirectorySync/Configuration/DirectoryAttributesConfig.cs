using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>
/// Where in the directory's record a person's address and name are read from, as Dex's claim mapping does it.
/// </summary>
/// <remarks>
/// Each is an ordered list of field paths, such as <c>profile.email</c>, and the first that holds text wins. A list
/// here replaces the directory's own <see cref="Defaults"/> for that field. There is no path for the id, because it
/// must be the id the sign-in links the account by (ADR010).
/// </remarks>
public sealed class DirectoryAttributesConfig : IValidatableConfig
{
    public const string SectionName = "Directory:Attributes";

    public List<string> Email { get; set; } = [];

    public List<string> Name { get; set; } = [];

    /// <summary>What each directory reads a person's address and name from, unless rewritten.</summary>
    public static readonly IReadOnlyDictionary<string, (string[] Email, string[] Name)> Defaults =
        new Dictionary<string, (string[] Email, string[] Name)>(StringComparer.OrdinalIgnoreCase)
        {
            ["GitHub"] = (["email"], ["name"]),
            ["GitLab"] = (["email"], ["name"]),
            ["Entra"] = (["mail", "userPrincipalName"], ["displayName"]),
            ["Okta"] = (["profile.email", "profile.login"], ["profile.displayName"])
        };

    public IReadOnlyList<string> EmailFor(string directory) => Email.Count > 0 ? Email : Defaults[directory].Email;

    public IReadOnlyList<string> NameFor(string directory) => Name.Count > 0 ? Name : Defaults[directory].Name;

    public IEnumerable<string> Validate()
    {
        foreach (var (attribute, paths) in new[] { ("Email", Email), ("Name", Name) })
        {
            foreach (var path in paths)
            {
                if (path.Split('.').Any(segment => segment.Length is 0))
                    yield return $"{SectionName}:{attribute} has '{path}', which is not a field path such as profile.email.";
            }
        }
    }
}
