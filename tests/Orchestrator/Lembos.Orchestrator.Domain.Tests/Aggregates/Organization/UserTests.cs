using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

[TestClass]
public class UserTests
{
    private static User CreateUser() => new("Jane Doe", "jane@example.com");

    // Why: a User is identified to people by name — an unnamed user can't be
    // displayed or attributed in audit trails.
    [TestMethod]
    public void Constructor_WithEmptyName_Throws()
    {
        // Given
        var blankName = "  ";

        // When
        var construct = () => new User(name: blankName, email: "jane@example.com");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: Email is the identity link to the external Identity Provider —
    // a user without one can never authenticate.
    [TestMethod]
    public void Constructor_WithEmptyEmail_Throws()
    {
        // Given
        var blankEmail = "  ";

        // When
        var construct = () => new User(name: "Jane Doe", email: blankEmail);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: new users must start as Invited, not Active — they haven't
    // completed onboarding (e.g. accepting an invite) yet.
    [TestMethod]
    public void Constructor_SetsStatusToInvited()
    {
        // Given / When
        var user = CreateUser();

        // Then
        Assert.AreEqual(PrincipalStatus.Invited, user.Status);
    }

    // Why: creation must be observable the same way every other mutation is —
    // this is the admin-invite path specifically, as distinct from
    // CreateSelfRegistered's own event assertion below.
    [TestMethod]
    public void Constructor_RaisesUserCreatedDomainEvent()
    {
        // Given / When
        var user = CreateUser();

        // Then
        var raised = user.DomainEvents!.OfType<UserCreatedDomainEvent>().Single();
        Assert.AreEqual(user.Id, raised.UserId);
        Assert.AreEqual("jane@example.com", raised.Email);
    }

    // Why: role assignment drives RBAC — downstream authorization/notification
    // handlers depend on this event to react to a grant.
    [TestMethod]
    public void AssignRole_RaisesUserRoleAssignedDomainEvent()
    {
        // Given
        var user = CreateUser();
        user.ClearDomainEvents();
        var role = new Role("Contributor");

        // When
        user.AssignRole(role, assignedById: null);

        // Then
        Assert.HasCount(1, user.Roles);
        var raised = user.DomainEvents!.OfType<UserRoleAssignedDomainEvent>().Single();
        Assert.AreEqual(user.Id, raised.UserId);
        Assert.AreEqual(role.Id, raised.RoleId);
        Assert.AreEqual("Contributor", raised.RoleName);
    }

    // Why: re-assigning an already-held role must be idempotent — a retried
    // request must not duplicate the assignment or re-fire the event.
    [TestMethod]
    public void AssignRole_WhenAlreadyAssigned_IsNoOp()
    {
        // Given
        var user = CreateUser();
        var role = new Role("Contributor");
        user.AssignRole(role, assignedById: null);
        user.ClearDomainEvents();

        // When
        user.AssignRole(role, assignedById: null);

        // Then
        Assert.HasCount(1, user.Roles);
        Assert.IsEmpty(user.DomainEvents!.OfType<UserRoleAssignedDomainEvent>());
    }

    // Why: a role granting a machine-only permission given to a person would hand them a usable cloud
    // credential. Identity withholds it from the token regardless, but the assignment would sit there
    // reading as granted while conferring nothing — so it is refused where it is made.
    [TestMethod]
    public void AssignRole_WhenRoleGrantsAMachineOnlyPermission_Throws()
    {
        // Given
        var user = CreateUser();
        user.ClearDomainEvents();
        var role = new Role("Runner", permissions: [Permission.AutomationWorkflowsRead, Permission.Internal.Execution.TargetSessions]);

        // When
        var assign = () => user.AssignRole(role, assignedById: null);

        // Then
        var refused = Assert.ThrowsExactly<OrchestratorDomainException>(assign);
        Assert.Contains("internal:execution:target-sessions", refused.Message);
        Assert.IsEmpty(user.Roles);
        Assert.IsEmpty(user.DomainEvents!.OfType<UserRoleAssignedDomainEvent>());
    }

    // Why: the three machine roles must stay unassignable to people by consequence of what they grant —
    // the rule has no list of role names, so a machine role that stopped granting a machine-only permission
    // would silently become assignable.
    [TestMethod]
    public void AssignRole_ForEachBuiltInMachineRole_Throws()
    {
        foreach (var builtIn in new[] { BuiltInRoles.Executor, BuiltInRoles.Provisioner, BuiltInRoles.Reconciler })
        {
            // Given
            var user = CreateUser();
            var role = Role.CreateSeeded(builtIn.Id, builtIn.Name, builtIn.Description, builtIn.Permissions);

            // When
            var assign = () => user.AssignRole(role, assignedById: null);

            // Then
            Assert.ThrowsExactly<OrchestratorDomainException>(assign, $"A person was given '{builtIn.Name}'.");
        }
    }

    // Why: the reverse must hold, or the rule would lock people out of the roles they are meant to hold.
    [TestMethod]
    public void AssignRole_ForEachBuiltInPersonRole_Succeeds()
    {
        foreach (var builtIn in new[] { BuiltInRoles.Contributor, BuiltInRoles.Maintainer, BuiltInRoles.Administrator })
        {
            // Given
            var user = CreateUser();
            var role = Role.CreateSeeded(builtIn.Id, builtIn.Name, builtIn.Description, builtIn.Permissions);

            // When
            user.AssignRole(role, assignedById: null);

            // Then
            Assert.HasCount(1, user.Roles, $"A person could not be given '{builtIn.Name}'.");
        }
    }

    // Why: role revocation must be observable so authorization caches can
    // invalidate the removed grant immediately.
    [TestMethod]
    public void RemoveRole_RaisesUserRoleRemovedDomainEvent()
    {
        // Given
        var user = CreateUser();
        var role = new Role("Contributor");
        user.AssignRole(role, assignedById: null);
        user.ClearDomainEvents();

        // When
        user.RemoveRole(role.Id, modifiedById: null);

        // Then
        Assert.IsEmpty(user.Roles);
        var raised = user.DomainEvents!.OfType<UserRoleRemovedDomainEvent>().Single();
        Assert.AreEqual(user.Id, raised.UserId);
        Assert.AreEqual(role.Id, raised.RoleId);
    }

    // Why: removing a role the user never had must be a safe no-op — a
    // retried remove call must not fail or emit a spurious event.
    [TestMethod]
    public void RemoveRole_WhenNotAssigned_IsNoOp()
    {
        // Given
        var user = CreateUser();
        user.ClearDomainEvents();

        // When
        user.RemoveRole(Guid.NewGuid(), modifiedById: null);

        // Then
        Assert.IsEmpty(user.DomainEvents!.OfType<UserRoleRemovedDomainEvent>());
    }

    // Why: Activate is the one legal transition out of Invited — this is the
    // "onboarding completed" invariant.
    [TestMethod]
    public void Activate_FromInvited_SetsStatusToActive()
    {
        // Given
        var user = CreateUser();

        // When
        user.Activate(modifiedById: null);

        // Then
        Assert.AreEqual(PrincipalStatus.Active, user.Status);
    }

    // Why: Activate must only apply to a freshly-invited user — activating an
    // already-active (or archived) user would mask a caller's logic error.
    [TestMethod]
    public void Activate_WhenNotInvited_Throws()
    {
        // Given
        var user = CreateUser();
        user.Activate(modifiedById: null);

        // When
        var activateAgain = () => user.Activate(modifiedById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(activateAgain);
    }

    // Why: the audit trail is built entirely from domain events, so a transition that
    // raised nothing would leave an account becoming active with no record of who
    // activated it or when.
    [TestMethod]
    public void Activate_RaisesUserActivatedDomainEvent()
    {
        // Given
        var user = CreateUser();
        var actor = Guid.CreateVersion7();
        user.ClearDomainEvents();

        // When
        user.Activate(modifiedById: actor);

        // Then
        var raised = user.DomainEvents!.OfType<UserActivatedDomainEvent>().Single();
        Assert.AreEqual(user.Id, raised.UserId);
        Assert.AreEqual(actor, raised.ActivatedById);
    }

    // Why: audit-only, not dispatched. The Identity-side consequences of a status
    // change are triggered by the Orchestrator's command handling per ADR007;
    // dispatching this too would give that sync a second, competing trigger.
    [TestMethod]
    public void UserActivatedDomainEvent_IsAuditOnly()
    {
        // Given
        var user = CreateUser();
        user.ClearDomainEvents();

        // When
        user.Activate(modifiedById: null);

        // Then
        var raised = user.DomainEvents!.OfType<UserActivatedDomainEvent>().Single();
        Assert.AreEqual("user", raised.EntityType);
        Assert.AreEqual("user-activated", raised.EventName);
    }

    // Why: the archive transition itself must actually take effect — every
    // other Archive test only covers rejection paths.
    [TestMethod]
    public void Archive_WhenValid_SetsStatusToArchived()
    {
        // Given
        var user = CreateUser();

        // When
        user.Archive(modifiedById: null);

        // Then
        Assert.AreEqual(PrincipalStatus.Archived, user.Status);
    }

    // Why: archiving is a one-way-until-restored transition — archiving twice
    // would silently double-fire any side effects if allowed.
    [TestMethod]
    public void Archive_WhenAlreadyArchived_Throws()
    {
        // Given
        var user = CreateUser();
        user.Archive(modifiedById: null);

        // When
        var archiveAgain = () => user.Archive(modifiedById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archiveAgain);
    }

    // Why: of the three status transitions this is the one that matters most for
    // compliance — archiving an account is the act that revokes someone's access, and
    // under GDPR-scope auditing "who de-provisioned this account" has to be answerable
    // from the trail rather than from a log line.
    [TestMethod]
    public void Archive_RaisesUserArchivedDomainEventCarryingTheActor()
    {
        // Given
        var user = CreateUser();
        var admin = Guid.CreateVersion7();
        user.ClearDomainEvents();

        // When
        user.Archive(modifiedById: admin);

        // Then
        var raised = user.DomainEvents!.OfType<UserArchivedDomainEvent>().Single();
        Assert.AreEqual(user.Id, raised.UserId);
        Assert.AreEqual(admin, raised.ArchivedById);
    }

    // Why: a user cannot archive or restore themselves (docs/domain/organization/lifecycle.md, "User").
    // Without this, a user could lock themselves out. Worse, a user an administrator archived for cause
    // could restore themselves, and nobody else would have agreed to it.
    [TestMethod]
    public void Archive_BySelf_Throws()
    {
        // Given
        var user = CreateUser();

        // When
        var archive = () => user.Archive(modifiedById: user.Id);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archive);
    }

    // Why: restoring only makes sense from the archived state — restoring an
    // already-active user would mask a caller's logic error.
    [TestMethod]
    public void Restore_WhenNotArchived_Throws()
    {
        // Given
        var user = CreateUser();

        // When
        var restore = () => user.Restore(modifiedById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    // Why: same self-service restriction as Archive_BySelf_Throws, for the
    // reverse transition.
    [TestMethod]
    public void Restore_BySelf_Throws()
    {
        // Given
        var user = CreateUser();
        user.Archive(modifiedById: null);

        // When
        var restore = () => user.Restore(modifiedById: user.Id);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    // Why: Restore must bring an archived user back to Active (not, say,
    // back to Invited) — access is fully reinstated, not re-onboarded.
    [TestMethod]
    public void Restore_AfterArchive_SetsStatusToActive()
    {
        // Given
        var user = CreateUser();
        user.Archive(modifiedById: null);

        // When
        user.Restore(modifiedById: null);

        // Then
        Assert.AreEqual(PrincipalStatus.Active, user.Status);
    }

    // Why: re-granting access is as auditable as revoking it — arguably more so,
    // since it is the transition an attacker would want.
    [TestMethod]
    public void Restore_RaisesUserRestoredDomainEventCarryingTheActor()
    {
        // Given
        var user = CreateUser();
        var admin = Guid.CreateVersion7();
        user.Archive(modifiedById: admin);
        user.ClearDomainEvents();

        // When
        user.Restore(modifiedById: admin);

        // Then
        var raised = user.DomainEvents!.OfType<UserRestoredDomainEvent>().Single();
        Assert.AreEqual(user.Id, raised.UserId);
        Assert.AreEqual(admin, raised.RestoredById);
    }

    // Why: a blank name is meaningless the same way an unnamed user is at
    // construction — UpdateName must enforce the same invariant, not just
    // the constructor.
    [TestMethod]
    public void UpdateName_WithEmptyName_Throws()
    {
        // Given
        var user = CreateUser();

        // When
        var updateName = () => user.UpdateName("  ", modifiedById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(updateName);
    }

    // Why: the happy path must actually change the field — a rename that
    // silently no-ops would be a worse bug than one that throws.
    [TestMethod]
    public void UpdateName_WithValidName_UpdatesName()
    {
        // Given
        var user = CreateUser();

        // When
        user.UpdateName("Jane Smith", modifiedById: null);

        // Then
        Assert.AreEqual("Jane Smith", user.Name);
    }

    // Why: Description is optional free text with no format invariant to
    // reject — the only thing worth locking in is that the value actually
    // lands on the entity.
    [TestMethod]
    public void UpdateMetadata_UpdatesDescription()
    {
        // Given
        var user = CreateUser();

        // When
        user.UpdateMetadata("Platform engineer", modifiedById: null);

        // Then
        Assert.AreEqual("Platform engineer", user.Description);
    }

    // Why: Email is the authentication identity link — it can never be
    // cleared, only changed to another valid value.
    [TestMethod]
    public void ChangeEmail_WithEmptyEmail_Throws()
    {
        // Given
        var user = CreateUser();

        // When
        var changeEmail = () => user.ChangeEmail("  ", modifiedById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(changeEmail);
    }

    // Why: the happy path must actually change the field, matching
    // UpdateName_WithValidName_UpdatesName's coverage for the same shape of
    // invariant.
    [TestMethod]
    public void ChangeEmail_WithValidEmail_UpdatesEmail()
    {
        // Given
        var user = CreateUser();

        // When
        user.ChangeEmail("jane.doe@example.com", modifiedById: null);

        // Then
        Assert.AreEqual("jane.doe@example.com", user.Email);
    }

    // Why: ReplaceTags is a full overwrite, not a merge — the old set must
    // be gone once the new set is applied, the same contract Role's
    // ReplacePermissions has.
    [TestMethod]
    public void ReplaceTags_ReplacesExistingTags()
    {
        // Given
        var user = new User("Jane Doe", "jane@example.com", tags: ["old-tag"]);

        // When
        user.ReplaceTags(["new-tag"], modifiedById: null);

        // Then
        Assert.AreSequenceEqual(["new-tag"], user.Tags.ToList(), SequenceOrder.InAnyOrder);
    }

    // Why: same full-overwrite contract as ReplaceTags, for Links.
    [TestMethod]
    public void ReplaceLinks_ReplacesExistingLinks()
    {
        // Given
        var user = CreateUser();
        var link = new EntityLink("https://example.com", null, null, null);

        // When
        user.ReplaceLinks([link], modifiedById: null);

        // Then
        Assert.HasCount(1, user.Links);
        Assert.AreEqual(link, user.Links.Single());
    }

    // ── CreateSelfRegistered ──

    // The id Identity minted for the account. Self-registration adopts it rather than generating one, so
    // the same person is a single identifier in both services and a token's sub resolves here.
    private static readonly Guid IdentityId = Guid.Parse("0199a1f0-0000-7000-8000-00000000abcd");

    // Why: a user the directory lists arrives Active, because the directory already proved their
    // membership. An invited user starts as Invited (docs/domain/organization/behaviors.md, "Register a
    // user from the directory"). This status is what tells the two ways of creating a user apart.
    [TestMethod]
    public void CreateSelfRegistered_SetsStatusToActive()
    {
        // Given / When
        var user = User.CreateSelfRegistered(IdentityId, "Jane Doe", "jane@example.com", PlatformPrincipal.Id);

        // Then
        Assert.AreEqual(PrincipalStatus.Active, user.Status);
    }

    // Why: proves the type-specific factory still reaches the same
    // constructor path and Created event as the admin-invite constructor —
    // the two creation paths differ only in starting Status.
    [TestMethod]
    public void CreateSelfRegistered_RaisesUserCreatedDomainEvent()
    {
        // Given / When
        var user = User.CreateSelfRegistered(IdentityId, "Jane Doe", "jane@example.com", PlatformPrincipal.Id);

        // Then
        var raised = user.DomainEvents!.OfType<UserCreatedDomainEvent>().Single();
        Assert.AreEqual(user.Id, raised.UserId);
        Assert.AreEqual("jane@example.com", raised.Email);
    }

    // Why: the self-registration path must not bypass the same required-field
    // invariants the admin-invite constructor enforces.
    [TestMethod]
    public void CreateSelfRegistered_WithEmptyName_Throws()
    {
        // Given / When
        var construct = () => User.CreateSelfRegistered(IdentityId, "   ", "jane@example.com", PlatformPrincipal.Id);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: same as above, for Email.
    [TestMethod]
    public void CreateSelfRegistered_WithEmptyEmail_Throws()
    {
        // Given / When
        var construct = () => User.CreateSelfRegistered(IdentityId, "Jane Doe", "   ", PlatformPrincipal.Id);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Invitation ──

    // Why: an invitation link stops working after a day, and the person then had no way in at all — nothing could send
    // them another.
    [TestMethod]
    public void ResendInvitation_WhenInvited_AsksForOneAndTouches()
    {
        // Given
        var user = CreateUser();
        var token = user.ConcurrencyToken;
        user.ClearDomainEvents();

        // When
        user.ResendInvitation(requestedById: null);

        // Then
        Assert.HasCount(1, user.DomainEvents!.OfType<UserInvitationResentDomainEvent>());
        Assert.AreEqual(token + 1, user.ConcurrencyToken);
    }

    // Why: a fresh link for somebody who already accepted would be a second way into a live account.
    [TestMethod]
    public void ResendInvitation_OnceAccepted_Throws()
    {
        // Given
        var user = CreateUser();
        user.Activate(modifiedById: null);

        // When
        var resend = () => user.ResendInvitation(requestedById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(resend);
    }

    [TestMethod]
    public void ResendInvitation_WhenArchived_Throws()
    {
        // Given
        var user = CreateUser();
        user.Archive(modifiedById: Guid.CreateVersion7());

        // When
        var resend = () => user.ResendInvitation(requestedById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(resend);
    }

    // ── Identity sync ──

    // Why: the Portal renews a person's token only once the wait clears. A role change that recorded no wait
    // would be renewed at once — before Identity holds it — and the screen would keep the old permissions.
    [TestMethod]
    public void AssignRole_AwaitsIdentityAtTheVersionItMade()
    {
        // Given
        var user = CreateUser();

        // When
        user.AssignRole(new Role("Contributor"), assignedById: null);

        // Then
        Assert.IsTrue(user.AwaitsIdentitySync);
        Assert.AreEqual(user.ConcurrencyToken, user.PendingAccessConcurrencyToken);
    }

    [TestMethod]
    public void RemoveRoleAndArchive_EachAwaitIdentity()
    {
        // Given
        var role = new Role("Contributor");
        var leaver = CreateUser();
        leaver.AssignRole(role, assignedById: null);
        leaver.ConfirmIdentitySynced(leaver.ConcurrencyToken, confirmedById: null);
        var archived = CreateUser();

        // When
        leaver.RemoveRole(role.Id, modifiedById: null);
        archived.Archive(modifiedById: null);

        // Then
        Assert.IsTrue(leaver.AwaitsIdentitySync);
        Assert.IsTrue(archived.AwaitsIdentitySync);
    }

    // Why: a rename or a new address reaches Identity too, but changes nothing a token carries — a wait there
    // would show a profile edit as "not yet in effect" and renew the person's token for nothing.
    [TestMethod]
    public void AProfileChange_AwaitsNothing()
    {
        // Given
        var user = CreateUser();

        // When
        user.UpdateName("Jane Roe", modifiedById: null);
        user.ChangeEmail("jane.roe@example.com", modifiedById: null);

        // Then
        Assert.IsFalse(user.AwaitsIdentitySync);
    }

    [TestMethod]
    public void ConfirmIdentitySynced_AtTheChangesVersion_ClearsTheWaitAndSaysSo()
    {
        // Given
        var user = CreateUser();
        user.AssignRole(new Role("Contributor"), assignedById: null);
        var read = user.ConcurrencyToken;
        user.ClearDomainEvents();

        // When
        user.ConfirmIdentitySynced(read, confirmedById: null);

        // Then
        Assert.IsFalse(user.AwaitsIdentitySync);
        Assert.AreEqual(read + 1, user.ConcurrencyToken, "a page showing the wait re-reads only a newer version");
        Assert.AreEqual(read, user.DomainEvents!.OfType<UserAccessSyncedDomainEvent>().Single().ConcurrencyToken);
    }

    // Why: syncs for one person overlap. One that read them before the change carried the old roles to
    // Identity, and letting it clear the wait would show the change in effect while every token still lacks it.
    [TestMethod]
    public void ConfirmIdentitySynced_ReadBeforeTheChange_KeepsTheWait()
    {
        // Given
        var user = CreateUser();
        var readBefore = user.ConcurrencyToken;
        user.AssignRole(new Role("Contributor"), assignedById: null);
        user.ClearDomainEvents();

        // When
        user.ConfirmIdentitySynced(readBefore, confirmedById: null);

        // Then
        Assert.IsTrue(user.AwaitsIdentitySync);
        Assert.IsEmpty(user.DomainEvents ?? []);
    }

    [TestMethod]
    public void ConfirmIdentitySynced_WithNothingOwed_IsNoOp()
    {
        // Given
        var user = CreateUser();
        var token = user.ConcurrencyToken;
        user.ClearDomainEvents();

        // When
        user.ConfirmIdentitySynced(token, confirmedById: null);

        // Then
        Assert.AreEqual(token, user.ConcurrencyToken);
        Assert.IsEmpty(user.DomainEvents ?? []);
    }

    // Why: no sync runs for the principals both services seed, so a wait recorded on the bootstrap
    // administrator would never clear, and their page would say a change never took effect.
    [TestMethod]
    public void AnAccessChangeToTheSeededAdministrator_AwaitsNothing()
    {
        // Given
        var administrator = User.CreateSeeded(GlobalAdminUser.Id, GlobalAdminUser.Name, "admin@example.com");

        // When
        administrator.AssignRole(new Role("Contributor"), assignedById: null);

        // Then
        Assert.IsFalse(administrator.AwaitsIdentitySync);
    }
}
