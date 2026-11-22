using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// The token-level half of "no person holds a machine-only permission" — the half that holds however the
/// person came to hold the role (see ADR006).
/// </summary>
[TestClass]
public class MachineOnlyAuthorityTests
{
    private static HashSet<string> Granted(params Permission[] permissions) =>
        new(permissions.Select(permission => permission.ToString()), StringComparer.Ordinal);

    // Why: this is the guarantee. A person whose role grants an internal permission — assigned before the rule, or
    // re-scoped around it — must still be issued a token that cannot turn a stored credential into a usable one.
    [TestMethod]
    public void APersonsAuthority_LosesEveryInternalPermission()
    {
        // Given
        var person = new ApplicationUser { DisplayName = "Ada Lovelace", Type = AccountType.Human };
        var permissions = Granted([.. Permission.GetInternal(), Permission.CatalogComponentsRead]);

        // When
        var withheld = MachineOnlyAuthority.WithholdFrom(person, permissions);

        // Then
        Assert.AreEqual(Permission.GetInternal().Count, withheld);
        Assert.AreSequenceEqual(["catalog:components:read"], [.. permissions], SequenceOrder.InAnyOrder);
    }

    // Why: the filter goes by the scope, not by the list. A value in the internal scope that a newer Orchestrator
    // defines and this Identity does not yet know must not reach a person's token because the list fell behind.
    [TestMethod]
    public void APersonsAuthority_LosesAnInternalValueNoListNames()
    {
        // Given
        var person = new ApplicationUser { DisplayName = "Ada Lovelace", Type = AccountType.Human };
        var permissions = new HashSet<string>(["internal:execution:something-new", "catalog:components:read"], StringComparer.Ordinal);

        // When
        var withheld = MachineOnlyAuthority.WithholdFrom(person, permissions);

        // Then
        Assert.AreEqual(1, withheld);
        Assert.AreSequenceEqual(["catalog:components:read"], [.. permissions]);
    }

    // Why: the filter is for people. Applied to machines, the Execution Agent's token would carry nothing
    // that lets it run anything, and every run would fail as a refusal.
    [TestMethod]
    public void AServiceAccountsAuthority_IsLeftWhole()
    {
        // Given
        var machine = new ApplicationUser { DisplayName = "Execution Agent", Type = AccountType.Service };
        var permissions = Granted([.. BuiltInRoles.ExecutorPermissions]);

        // When
        var withheld = MachineOnlyAuthority.WithholdFrom(machine, permissions);

        // Then
        Assert.AreEqual(0, withheld);
        Assert.HasCount(BuiltInRoles.ExecutorPermissions.Count, permissions);
    }
}
