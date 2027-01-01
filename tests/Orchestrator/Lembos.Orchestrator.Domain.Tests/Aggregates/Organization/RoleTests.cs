using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

[TestClass]
public class RoleTests
{
    private static Role CreateRole() => new("Reviewer");

    // Why: a Role is a display container referenced by name throughout the
    // UI — an unnamed role can't be selected or shown.
    [TestMethod]
    public void Constructor_WithEmptyName_Throws()
    {
        // Given
        var blankName = "  ";

        // When
        var construct = () => new Role(name: blankName);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: permission grants must be observable — authorization caches and
    // audit logs depend on this event to react to an access change.
    [TestMethod]
    public void AddPermission_RaisesRolePermissionsChangedDomainEvent()
    {
        // Given
        var role = CreateRole();
        role.ClearDomainEvents();

        // When
        role.AddPermission(Permission.CatalogComponentsRead, modifiedByUserId: null);

        // Then
        Assert.Contains(Permission.CatalogComponentsRead, role.Permissions);
        var raised = role.DomainEvents!.OfType<RolePermissionsChangedDomainEvent>().Single();
        Assert.AreEqual(role.Id, raised.RoleId);
        CollectionAssert.Contains(raised.Permissions.ToList(), Permission.CatalogComponentsRead.ToString());
    }

    // Why: re-adding a permission the role already has must be idempotent —
    // a retried request must not duplicate the grant or re-fire the event.
    [TestMethod]
    public void AddPermission_WhenAlreadyPresent_IsNoOp()
    {
        // Given
        var role = CreateRole();
        role.AddPermission(Permission.CatalogComponentsRead, modifiedByUserId: null);
        role.ClearDomainEvents();

        // When
        role.AddPermission(Permission.CatalogComponentsRead, modifiedByUserId: null);

        // Then
        Assert.HasCount(1, role.Permissions);
        Assert.IsEmpty(role.DomainEvents!.OfType<RolePermissionsChangedDomainEvent>());
    }

    // Why: permission revocation must be observable so authorization caches
    // can invalidate the removed grant immediately.
    [TestMethod]
    public void RemovePermission_RaisesRolePermissionsChangedDomainEvent()
    {
        // Given
        var role = CreateRole();
        role.AddPermission(Permission.CatalogComponentsRead, modifiedByUserId: null);
        role.ClearDomainEvents();

        // When
        role.RemovePermission(Permission.CatalogComponentsRead, modifiedByUserId: null);

        // Then
        Assert.IsEmpty(role.Permissions);
        var raised = role.DomainEvents!.OfType<RolePermissionsChangedDomainEvent>().Single();
        Assert.AreEqual(role.Id, raised.RoleId);
        Assert.IsEmpty(raised.Permissions);
    }

    // Why: removing a permission the role never had must be a safe no-op —
    // a retried remove call must not fail or emit a spurious event.
    [TestMethod]
    public void RemovePermission_WhenNotPresent_IsNoOp()
    {
        // Given
        var role = CreateRole();
        role.ClearDomainEvents();

        // When
        role.RemovePermission(Permission.CatalogComponentsRead, modifiedByUserId: null);

        // Then
        Assert.IsTrue(role.DomainEvents is null || !role.DomainEvents.OfType<RolePermissionsChangedDomainEvent>().Any());
    }

    // Why: ReplacePermissions is a full overwrite, not a merge — the old set
    // must be gone once the new set is applied.
    [TestMethod]
    public void ReplacePermissions_ReplacesExistingSet()
    {
        // Given
        var role = CreateRole();
        role.AddPermission(Permission.CatalogComponentsRead, modifiedByUserId: null);

        // When
        role.ReplacePermissions([Permission.CatalogSystemsRead, Permission.CatalogSystemsWrite], modifiedByUserId: null);

        // Then
        Assert.HasCount(2, role.Permissions);
        Assert.DoesNotContain(Permission.CatalogComponentsRead, role.Permissions);
    }

    // Why: a built-in role's permissions change only as a whole set, through ReplacePermissions
    // (docs/domain/organization/behaviors.md, "Change a Role's permissions"). An AddPermission that
    // worked would put one extra grant on Administrator, Maintainer or Contributor without that review.
    [TestMethod]
    public void AddPermission_OnBuiltInRole_Throws()
    {
        // Given
        var role = Role.CreateSeeded(Guid.NewGuid(), "Administrator", null, []);

        // When
        var addPermission = () => role.AddPermission(Permission.CatalogComponentsRead, modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(addPermission);
    }

    // Why: the same rule as AddPermission_OnBuiltInRole_Throws, for removal. A RemovePermission that
    // worked would take one grant away from a built-in role without that review.
    [TestMethod]
    public void RemovePermission_OnBuiltInRole_Throws()
    {
        // Given
        var role = Role.CreateSeeded(Guid.NewGuid(), "Administrator", null, [Permission.CatalogComponentsRead]);

        // When
        var removePermission = () => role.RemovePermission(Permission.CatalogComponentsRead, modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(removePermission);
    }

    // Why: ReplacePermissions is deliberately the one path left open on
    // built-in roles (a reviewed, atomic full-set swap) — this documents the
    // asymmetry against Add/RemovePermission explicitly rather than leaving
    // it implicit.
    [TestMethod]
    public void ReplacePermissions_OnBuiltInRole_Succeeds()
    {
        // Given
        var role = Role.CreateSeeded(Guid.NewGuid(), "Administrator", null, [Permission.CatalogComponentsRead]);

        // When
        role.ReplacePermissions([Permission.CatalogSystemsRead, Permission.CatalogSystemsWrite], modifiedByUserId: null);

        // Then
        Assert.HasCount(2, role.Permissions);
        Assert.DoesNotContain(Permission.CatalogComponentsRead, role.Permissions);
    }

    // Why: this permission asks for no reach (ADR006), so a role that holds it asks for reads of every team's
    // documentation. It is for the role a CI system's account is given, and a Contributor has Read again instead.
    [TestMethod]
    public void RefreshingDocumentationOnAPush_IsTheMaintainersAndTheAdministratorsAlone()
    {
        // When
        var holders = BuiltInRoles.All
            .Where(role => role.Permissions.Contains(Permission.CatalogDocumentationRefresh))
            .Select(role => role.Name);

        // Then
        Assert.AreSequenceEqual(
            [BuiltInRoles.MaintainerName, BuiltInRoles.AdministratorName], holders, SequenceOrder.InAnyOrder);
    }

    // Why: built-in roles (Contributor/Maintainer/Administrator) are relied
    // on by name across the platform — renaming one would silently break
    // whatever assumes that name still exists.
    [TestMethod]
    public void UpdateName_OnBuiltInRole_Throws()
    {
        // Given
        var role = Role.CreateSeeded(Guid.NewGuid(), "Administrator", null, []);

        // When
        var updateName = () => role.UpdateName("New Name", modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(updateName);
    }

    // Why: a non-built-in role must still enforce the same non-blank-name
    // invariant the constructor does — UpdateName_OnBuiltInRole_Throws only
    // covers the built-in rejection, not ordinary validation.
    [TestMethod]
    public void UpdateName_WithEmptyName_Throws()
    {
        // Given
        var role = CreateRole();

        // When
        var updateName = () => role.UpdateName("  ", modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(updateName);
    }

    // Why: the happy path on a non-built-in role must actually change the field. Every
    // other UpdateName test covers a rejection path, so without this one the method
    // could refuse correctly and still do nothing when it accepted.
    [TestMethod]
    public void UpdateName_WithValidName_UpdatesName()
    {
        // Given
        var role = CreateRole();

        // When
        role.UpdateName("Senior Reviewer", modifiedByUserId: null);

        // Then
        Assert.AreEqual("Senior Reviewer", role.Name);
    }

    // Why: Description is optional free text with no format invariant and,
    // unlike UpdateName, isn't blocked on built-in roles — the only thing
    // worth locking in is that the value actually lands.
    [TestMethod]
    public void UpdateDescription_UpdatesDescription()
    {
        // Given
        var role = CreateRole();

        // When
        role.UpdateDescription("Reviews pull requests", modifiedByUserId: null);

        // Then
        Assert.AreEqual("Reviews pull requests", role.Description);
    }

    // Why: built-in roles must always exist — archiving one would leave
    // users who depend on it (e.g. the seeded Administrator) without access.
    [TestMethod]
    public void Archive_OnBuiltInRole_Throws()
    {
        // Given
        var role = Role.CreateSeeded(Guid.NewGuid(), "Administrator", null, []);

        // When
        var archive = () => role.Archive(modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archive);
    }

    // Why: the archive transition itself must actually take effect on a
    // non-built-in role — every other Archive test only covers rejection.
    [TestMethod]
    public void Archive_WhenValid_SetsStatusToArchived()
    {
        // Given
        var role = CreateRole();

        // When
        role.Archive(modifiedByUserId: null);

        // Then
        Assert.AreEqual(RoleStatus.Archived, role.Status);
    }

    // Why: archiving is a one-way-until-restored transition — archiving twice
    // would silently double-fire any side effects if allowed.
    [TestMethod]
    public void Archive_WhenAlreadyArchived_Throws()
    {
        // Given
        var role = CreateRole();
        role.Archive(modifiedByUserId: null);

        // When
        var archiveAgain = () => role.Archive(modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archiveAgain);
    }

    // Why: archiving a role withdraws whatever its permissions granted, so it belongs
    // in the audit trail for exactly the same reason a permission change does — and a
    // permission change already raised an event while this did not.
    [TestMethod]
    public void Archive_RaisesRoleArchivedDomainEventCarryingNameAndActor()
    {
        // Given
        var role = CreateRole();
        var admin = Guid.CreateVersion7();
        role.ClearDomainEvents();

        // When
        role.Archive(modifiedByUserId: admin);

        // Then
        var raised = role.DomainEvents!.OfType<RoleArchivedDomainEvent>().Single();
        Assert.AreEqual(role.Id, raised.RoleId);
        Assert.AreEqual(role.Name, raised.RoleName);
        Assert.AreEqual(admin, raised.ArchivedById);
    }

    // Why: restoring only makes sense from the archived state — restoring an
    // already-active role would mask a caller's logic error.
    [TestMethod]
    public void Restore_WhenNotArchived_Throws()
    {
        // Given
        var role = CreateRole();

        // When
        var restore = () => role.Restore(modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    // Why: the restore transition must actually take effect. The other Restore tests
    // cover rejection paths, so this is the one that proves the accepted path does
    // something.
    [TestMethod]
    public void Restore_AfterArchive_SetsStatusToActive()
    {
        // Given
        var role = CreateRole();
        role.Archive(modifiedByUserId: null);

        // When
        role.Restore(modifiedByUserId: null);

        // Then
        Assert.AreEqual(RoleStatus.Active, role.Status);
    }

    // Why: restoring a role re-grants everything it permits, so it is as auditable as
    // archiving it.
    [TestMethod]
    public void Restore_RaisesRoleRestoredDomainEventCarryingNameAndActor()
    {
        // Given
        var role = CreateRole();
        var admin = Guid.CreateVersion7();
        role.Archive(modifiedByUserId: admin);
        role.ClearDomainEvents();

        // When
        role.Restore(modifiedByUserId: admin);

        // Then
        var raised = role.DomainEvents!.OfType<RoleRestoredDomainEvent>().Single();
        Assert.AreEqual(role.Id, raised.RoleId);
        Assert.AreEqual(role.Name, raised.RoleName);
        Assert.AreEqual(admin, raised.RestoredById);
    }

    // Why: whether a role may be given to a person is derived from what it grants, never stored beside it,
    // so adding one machine-only permission must be enough to make it machine-only — and removing it enough
    // to make it assignable again.
    [TestMethod]
    public void IsMachineOnly_FollowsWhatTheRoleGrants()
    {
        // Given
        var role = CreateRole();
        role.AddPermission(Permission.InfrastructureBlueprintsRead, modifiedByUserId: null);
        Assert.IsFalse(role.IsMachineOnly);

        // When
        role.AddPermission(Permission.Internal.Checks.Record, modifiedByUserId: null);

        // Then
        Assert.IsTrue(role.IsMachineOnly);
        Assert.AreSequenceEqual(["internal:checks:record"], [.. role.InternalPermissions]);

        // When
        role.RemovePermission(Permission.Internal.Checks.Record, modifiedByUserId: null);

        // Then
        Assert.IsFalse(role.IsMachineOnly);
    }

    // ── Identity sync ──

    // Why: every holder's Portal renews their token when the role's wait clears. A permission change that
    // recorded none would leave every holder on the old permissions until their next routine refresh.
    [TestMethod]
    public void APermissionChangeArchiveOrRestore_AwaitsIdentity()
    {
        // Given
        var widened = CreateRole();
        var archived = CreateRole();
        var restored = CreateRole();
        restored.Archive(modifiedByUserId: null);
        restored.ConfirmIdentitySynced(restored.ConcurrencyToken, confirmedById: null);

        // When
        widened.AddPermission(Permission.CatalogComponentsRead, modifiedByUserId: null);
        archived.Archive(modifiedByUserId: null);
        restored.Restore(modifiedByUserId: null);

        // Then
        Assert.AreEqual(widened.ConcurrencyToken, widened.PendingAccessConcurrencyToken);
        Assert.IsTrue(archived.AwaitsIdentitySync);
        Assert.IsTrue(restored.AwaitsIdentitySync);
    }

    // Why: built-in roles are seeded on both sides and never synced. Startup reconciles a drifted set through
    // ReplacePermissions, and a wait recorded there would never clear on any of the roles the platform ships.
    [TestMethod]
    public void ABuiltInRolesPermissionChange_AwaitsNothing()
    {
        // Given
        var builtIn = Role.CreateSeeded(Guid.CreateVersion7(), "Viewer", null, []);

        // When
        builtIn.ReplacePermissions([Permission.CatalogComponentsRead], modifiedByUserId: null);

        // Then
        Assert.IsFalse(builtIn.AwaitsIdentitySync);
    }

    [TestMethod]
    public void ConfirmIdentitySynced_ClearsTheWaitOnlyFromTheChangesVersionOn()
    {
        // Given
        var role = CreateRole();
        var readBefore = role.ConcurrencyToken;
        role.AddPermission(Permission.CatalogComponentsRead, modifiedByUserId: null);
        var readAfter = role.ConcurrencyToken;
        role.ClearDomainEvents();

        // When
        role.ConfirmIdentitySynced(readBefore, confirmedById: null);
        var stillWaiting = role.AwaitsIdentitySync;
        role.ConfirmIdentitySynced(readAfter, confirmedById: null);

        // Then
        Assert.IsTrue(stillWaiting);
        Assert.IsFalse(role.AwaitsIdentitySync);
        Assert.AreEqual(readAfter, role.DomainEvents!.OfType<RoleAccessSyncedDomainEvent>().Single().ConcurrencyToken);
    }
}
