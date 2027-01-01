using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Authorization;

/// <summary>
/// What the roles only machines hold are allowed to reach.
/// </summary>
/// <remarks>
/// <b>These lists are the answer to "what may the platform do", and nothing else checks them.</b> They
/// were written to replace a background worker that resolved to a principal holding every permission and
/// bypassing the ownership layer outright — see <c>ProvisionerPermissions</c>, which says so. A list that
/// quietly grows back towards that is the failure they exist to prevent, and it has no other symptom: a
/// widened machine role makes nothing fail, it makes something that should have been refused succeed.
/// <para>
/// So the property tested is the shape of the reach rather than its exact contents. Adding a read the
/// execution path needs should not fail a test — that is ordinary work, and step 2 of the deployment plan
/// is exactly that. Adding a <em>write</em> to an aggregate the agent has no business editing should.
/// </para>
/// </remarks>
[TestClass]
public class MachineRoleReachTests
{
    /// <summary>The public verbs that change something, as opposed to the ones that look at it.</summary>
    private static readonly string[] Changing = ["write", "archive", "approve", "delete", "quarantine", "manage", "invite"];

    /// <remarks>
    /// Every internal permission counts, whatever it is called: each is the platform acting — recording, driving,
    /// or obtaining a usable secret, which writes nothing but belongs with the actions justified one at a time.
    /// </remarks>
    private static bool IsChanging(Permission permission) =>
        permission.IsInternal || Changing.Contains(permission.Action, StringComparer.Ordinal);

    // Why: the Execution Agent runs a tool against somebody's cloud account with a credential it asked for
    // itself. Every one of these is a decision, and the list is short enough to read precisely so that it
    // stays short enough to read.
    [TestMethod]
    public void TheExecutor_ChangesOnlyTheRunItWasStartedFor_AndWhatThatRunProduced()
    {
        var changing = BuiltInRoles.ExecutorPermissions
            .Where(IsChanging)
            .Select(permission => permission.ToString())
            .Order(StringComparer.Ordinal);

        Assert.AreSequenceEqual(
            [
                // Material a check presents, and what the check found — about a credential, a target, a version's
                // artifact — observations, not the power to register, re-point or publish.
                "internal:checks:material",
                "internal:checks:record",
                // How a read of the directory went, when its credential is checked.
                "internal:directory:reads",
                // The run's own record — statuses, steps, transcripts, what it completed with — and what it built onto
                // the slot and left running, and the follow-on it asks for.
                "internal:execution:logs",
                // A credential to fetch a private module or chart with. Audited on every exercise.
                "internal:execution:source-credentials",
                // Access to the state Lembos keeps for the run it is performing, for that run and address alone.
                "internal:execution:state",
                // The one permission that yields a usable session. Audited on every exercise.
                "internal:execution:target-sessions",
                // The steps of the workflows it runs — a connection check's — moved as each did: started, failed,
                // skipped, inactive, interrupted. What a step found is recorded as its subject's observation.
                "internal:execution:workflows",
                // Removing audit entries and transcripts the Orchestrator's own age has made due, and drift checks its
                // own rule no longer keeps: a check that told nobody of drift, past an instance's latest three.
                "internal:retention:audit-log",
                "internal:retention:drift-checks",
                "internal:retention:transcripts"
            ], [.. changing], "The Execution Agent changed something new. Every entry here is a decision — if this is "
                              + "deliberate, add it to the expected list with the reason; if it is not, it is a machine role "
                              + "growing back towards the omnipotent worker these lists replaced.");
    }

    // Why: the distinction the whole scheme rests on. A fleet that could approve its own runs could approve
    // a production apply, which is why the executor starts its own execution rather than approving it —
    // see RunSteps.StartExecutionAsync, which used to call approve and failed every non-production run.
    [TestMethod]
    public void NoMachineRole_CanApproveAnything()
    {
        foreach (var role in new[]
                 {
                     BuiltInRoles.Executor, BuiltInRoles.Provisioner, BuiltInRoles.Reconciler
                 })
        {
            Assert.DoesNotContain(
                permission =>
                    string.Equals(permission.Action, "approve", StringComparison.Ordinal), role.Permissions,
                $"'{role.Name}' can approve. Approval is a person's decision, always.");
        }
    }

    // Why: the three machine roles are separate so that a bug in one cannot do the others' work. The
    // Execution Agent reaching a cloud account has no business creating principals, and the Directory
    // Synchronizer creating principals has no business reaching a cloud account.
    [TestMethod]
    public void TheMachineRoles_DoNotOverlapInWhatTheyChange()
    {
        var executor = BuiltInRoles.ExecutorPermissions.Where(IsChanging).Select(p => p.ToString()).ToHashSet(StringComparer.Ordinal);
        var provisioner = BuiltInRoles.ProvisionerPermissions.Where(IsChanging).Select(p => p.ToString()).ToHashSet(StringComparer.Ordinal);

        executor.IntersectWith(provisioner);

        // Shared on purpose: how a read of the directory went is recorded by the sync on every run and by a check of the
        // directory's credential when somebody asks for one. Growing this set is what this test refuses.
        executor.ExceptWith([InternalPermissionNames.Directory.Reads]);

        Assert.IsEmpty(
executor,
            "The Execution Agent and the Directory Synchronizer can now change the same thing: "
            + string.Join(", ", executor.Order(StringComparer.Ordinal)));
    }

    // Why: nothing held by a machine may be the administrator, which is the flag that bypasses the
    // ownership layer entirely.
    [TestMethod]
    public void NoMachineRole_IsTheAdministrator()
    {
        foreach (var role in new[]
                 {
                     BuiltInRoles.Executor, BuiltInRoles.Provisioner, BuiltInRoles.Reconciler
                 })
        {
            Assert.IsFalse(role.IsAdministrator, $"'{role.Name}' is an administrator.");
        }
    }

    // Why: an agent reads and nothing more until it can propose changes for a person to approve. A role that granted one
    // write would let an agent make that change at once, with the authority of whoever it acts for (ADR006).
    [TestMethod]
    public void TheAgentRunner_ChangesNothing()
    {
        var granted = BuiltInServiceAccounts.AgentRunner.Roles
            .SelectMany(name => BuiltInRoles.All.Single(role => role.Name == name).Permissions)
            .ToList();

        Assert.IsNotEmpty(granted);
        Assert.IsEmpty(granted.Where(permission => permission.Action != "read").Select(permission => permission.ToString()));
    }

    // ── Internal permissions ──

    // Why: the rule is derived from what a role grants, so "never by a person" holds only while each machine
    // role grants at least one internal permission. One that stopped would become assignable to people
    // without anything failing.
    [TestMethod]
    public void EveryMachineRole_IsMachineOnly()
    {
        foreach (var role in new[]
                 {
                     BuiltInRoles.Executor, BuiltInRoles.Provisioner, BuiltInRoles.Reconciler, BuiltInRoles.Notifier,
                     BuiltInRoles.Watcher
                 })
        {
            Assert.IsTrue(role.IsMachineOnly, $"'{role.Name}' grants nothing internal, so a person can be given it.");
        }
    }

    // Why: what makes an act a machine's is that it is never a person's. A machine role holding a public write would
    // be the platform doing, under a person's authority, something that person's role also lets them do — the line
    // this set of permissions draws. Reads it may share: a machine reads what it acts on.
    [TestMethod]
    public void NoMachineRole_HoldsAPublicWrite()
    {
        foreach (var role in BuiltInRoles.All.Where(role => role.IsMachineOnly))
        {
            var publicWrites = role.Permissions
                .Where(permission => !permission.IsInternal && permission.Action != "read")
                .Select(permission => permission.ToString())
                .ToList();

            Assert.IsEmpty(publicWrites, $"'{role.Name}' holds {string.Join(", ", publicWrites)}.");
        }
    }

    // Why: Administrator used to be every permission, which put the two secret-yielding permissions and the
    // account-minting one in every administrator's token while the comments on each said only a machine held
    // them. A role a person holds that grants one is that gap reopening.
    [TestMethod]
    public void NoRoleAPersonHolds_GrantsAnInternalPermission()
    {
        foreach (var role in new[] { BuiltInRoles.Contributor, BuiltInRoles.Maintainer, BuiltInRoles.Viewer, BuiltInRoles.Administrator })
        {
            var machineOnly = role.Permissions.Where(permission => permission.IsInternal).Select(p => p.ToString());
            Assert.IsFalse(role.IsMachineOnly, $"'{role.Name}' grants {string.Join(", ", machineOnly)}.");
        }
    }

    // Why: an internal permission no machine role grants is one nothing can exercise — the command that requires it
    // would be refused for everyone, which reads as a broken integration rather than a missing grant. The platform's
    // own in-process actor counts: it publishes what a group's webhooks are owed.
    [TestMethod]
    public void EveryInternalPermission_IsGrantedToSomeMachineRole()
    {
        var granted = BuiltInRoles.All
            .Where(role => role.IsMachineOnly)
            .SelectMany(role => role.Permissions)
            .Concat(PlatformActor.Instance.Permissions)
            .ToHashSet();

        var orphaned = Permission.GetInternal().Where(permission => !granted.Contains(permission)).ToList();

        Assert.IsEmpty(orphaned, $"Nothing can exercise: {string.Join(", ", orphaned)}.");
    }

    // Why: the agent runner acts for a person and holds a person's role; it must keep doing so. If its role
    // became machine-only, delegation would intersect a person's authority with one they cannot hold.
    [TestMethod]
    public void EveryServiceAccountsRole_IsBuiltIn_AndTheAgentRunnersIsHoldableByPeople()
    {
        foreach (var (account, roleName) in BuiltInServiceAccounts.All.SelectMany(
                     account => account.Roles.Select(roleName => (account, roleName))))
        {
            Assert.Contains(
                role => role.Name == roleName, BuiltInRoles.All,
                $"'{account.Name}' holds '{roleName}', which is not a built-in role.");
        }

        var runner = BuiltInRoles.All.Single(role => role.Name == BuiltInServiceAccounts.AgentRunner.Roles.Single());
        Assert.IsFalse(runner.IsMachineOnly, "The agent runner's role is one no person may hold.");
    }
}
