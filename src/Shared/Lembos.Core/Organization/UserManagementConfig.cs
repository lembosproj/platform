using Lembos.Core.Authorization;
using Lembos.Core.Configuration;

namespace Lembos.Core.Organization;

/// <summary>Where authority over who exists, and over their name and address, lives.</summary>
/// <remarks>One setting that all four processes read, so they never disagree (ADR010).</remarks>
public enum UserManagementMode
{
    /// <summary>
    /// The platform owns its people. An administrator invites them; the Orchestrator is authoritative for
    /// name and address and pushes them to Identity.
    /// </summary>
    SelfManaged = 0,

    /// <summary>
    /// An external directory owns its people, and their name and address. Invitations and edits to name and address
    /// are refused, because the next sync would revert them (ADR010).
    /// </summary>
    DirectorySourced = 1
}

/// <summary>The mode, as configuration. Bound by every service that has to agree about it.</summary>
public sealed class UserManagementConfig : IValidatableConfig
{
    public const string SectionName = "UserManagement";

    /// <remarks>The default needs no external system (ADR010).</remarks>
    public UserManagementMode Mode { get; set; } = UserManagementMode.SelfManaged;

    public bool IsDirectorySourced => Mode is UserManagementMode.DirectorySourced;

    /// <summary>Whether the directory also decides what people may <em>do</em>.</summary>
    /// <remarks>
    /// The app host sets it from whether any group is bound to a role. A service needs only this to refuse a role
    /// change that the next sync would revert. It is false in directory-sourced mode when nothing is bound, which is
    /// the common case.
    /// </remarks>
    public bool DirectoryOwnsRoles { get; set; }

    /// <summary>The value of <see cref="DefaultRole"/> that gives a newcomer nothing.</summary>
    public const string NoRole = "None";

    /// <summary>
    /// The built-in role a person starts with — Viewer unless the installation says otherwise, or <see cref="NoRole"/>.
    /// </summary>
    /// <remarks>
    /// Where the directory owns roles, membership also gives this role, beside the bindings. Administrator is never a
    /// default (ADR010).
    /// </remarks>
    public string DefaultRole { get; set; } = BuiltInRoles.ViewerName;

    /// <summary>Null when newcomers start with no role.</summary>
    public string? DefaultRoleName => string.Equals(DefaultRole, NoRole, StringComparison.OrdinalIgnoreCase)
        ? null
        : DefaultRole;

    /// <summary>
    /// Checks the default role against the roles a person may hold. <see cref="Mode"/> is an enum, so the binder
    /// already rejects a value it cannot parse.
    /// </summary>
    public IEnumerable<string> Validate()
    {
        if (DefaultRoleName is not { } name)
            yield break;

        var defaults = BuiltInRoles.All
            .Where(role => !role.IsMachineOnly && role.Id != BuiltInRoles.AdministratorId)
            .Select(role => role.Name)
            .ToList();

        if (!defaults.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            yield return $"{SectionName}:DefaultRole is '{name}'. It is the role a person starts with: "
                         + $"{string.Join(", ", defaults)}, or {NoRole}.";
        }
    }
}
