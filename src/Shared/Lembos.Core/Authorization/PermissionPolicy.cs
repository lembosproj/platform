namespace Lembos.Core.Authorization;

/// <summary>A permission written as an authorization policy name.</summary>
/// <remarks>
/// It lives beside the permission set because both the code that declares a required permission and a host's
/// authorization code need it. In either of them, the other would have to depend on it.
/// </remarks>
public static class PermissionPolicy
{
    /// <summary>
    /// Distinguishes a policy this platform resolves from the closed set from any other policy a host has
    /// registered by name.
    /// </summary>
    private const string Prefix = "permission:";

    public static string For(string permission) => Prefix + permission;

    /// <summary>The permission a policy name asks for, or null when the name is not one of ours.</summary>
    public static string? PermissionFor(string policyName) =>
        policyName.StartsWith(Prefix, StringComparison.Ordinal)
            ? policyName[Prefix.Length..]
            : null;
}
