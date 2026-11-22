using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

/// <summary>A Microsoft Entra ID group, read as the directory through Microsoft Graph (ADR010).</summary>
public sealed class EntraDirectoryConfig : IValidatableConfig
{
    public const string SectionName = "Directory:Entra";

    public bool Enabled { get; set; }

    /// <summary>The object id of the group whose members, nested groups' included, are the roster.</summary>
    public string Group { get; set; } = string.Empty;

    public IEnumerable<string> Validate()
    {
        if (!Enabled)
            yield break;

        if (!Guid.TryParse(Group, out _))
            yield return $"{SectionName}:Group is '{Group}'. It is the group's object id, a GUID, not its name.";
    }
}
