using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// Keeps the internal permissions, which only the platform's own machines hold, out of a person's authority.
/// </summary>
/// <remarks>
/// The Orchestrator refuses to give a person such a role, but this service issues the claims every resource server
/// decides on, so withholding them here covers every way a person could have come to hold one (ADR006).
/// </remarks>
internal static class MachineOnlyAuthority
{
    /// <summary>Removes from <paramref name="permissions"/> what <paramref name="account"/> may not hold.</summary>
    /// <returns>How many were removed.</returns>
    public static int WithholdFrom(ApplicationUser account, HashSet<string> permissions) =>
        account.Type is AccountType.Service ? 0 : permissions.RemoveWhere(Permission.IsInternalValue);
}
