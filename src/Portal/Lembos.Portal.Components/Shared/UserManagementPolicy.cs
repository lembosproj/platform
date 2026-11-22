using Lembos.Core.Organization;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What the Portal may offer to do to a person, given who owns them.
/// </summary>
/// <remarks>
/// One place, not each page asking <c>IsDirectorySourced</c> and writing its own sentence. The sentences are the
/// point: a disabled control with no explanation looks like a bug, and five pages that word the same refusal in five
/// ways look like five different rules.
/// <para>
/// This mirrors the server and decides nothing. <c>UserManagementModeBehavior</c> refuses exactly the three commands
/// marked <c>[DirectoryOwned]</c>: inviting somebody, renaming them, and changing their address. So those are the
/// three named here. Everything else a person has is the platform's own annotation and stays editable in both modes:
/// a description, tags, links, their roles, and whether their access is active.
/// </para>
/// <para>
/// Both halves read the one setting that the app host distributes to all four services. If the Portal and the
/// Orchestrator ever disagree about it, the reader sees an edit succeed and then revert. The single setting exists to
/// prevent that failure, so this class asks the bound configuration instead of guessing the mode from anything it
/// can see.
/// </para>
/// </remarks>
public sealed class UserManagementPolicy(UserManagementConfig options)
{
    /// <summary>True when this platform owns its people and may be asked to change them.</summary>
    public bool CanManage => !options.IsDirectorySourced;

    /// <summary>
    /// Why a directory-owned field cannot be edited here, or null when it can.
    /// </summary>
    /// <remarks>
    /// It returns null in the ordinary case, so that a caller can pass it straight to
    /// <see cref="EntityAction.DisabledReason"/> without a conditional. No reason means "allowed".
    /// </remarks>
    public string? DirectoryOwns(string field) =>
        CanManage
            ? null
            : $"{field} is owned by the external directory this platform is configured against. "
              + "Change it there; the next sync brings it across.";

    /// <summary>The banner a page shows once, above everything the directory owns.</summary>
    public string? Notice =>
        CanManage
            ? null
            : "This platform is directory-sourced: an external directory decides who exists and owns their "
              + "name and address. Those cannot be changed here, and nobody can be invited. Descriptions, "
              + "tags, links and roles are the platform's own and stay editable.";
}
