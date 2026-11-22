using Lembos.Core.Execution;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.IdentitySync;

internal static class IdentitySyncPolicy
{
    public static readonly ActivityOptions Read = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(2),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    /// <summary>Shorter than a read, because a write that has not finished in a minute will not finish.</summary>
    public static readonly ActivityOptions Write = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };
}

/// <summary>
/// Makes one person's sign-in account agree with the platform's record of them.
/// </summary>
/// <remarks>
/// A reconciliation, not a delivery: it takes an id, reads what is true now and writes that. So two racing runs reach
/// the same answer (see ADR007).
/// </remarks>
[Workflow]
public class UserIdentitySyncWorkflow
{
    [WorkflowRun]
    public async Task<UserSyncResult> RunAsync(UserIdentitySyncRequest request)
    {
        var user = await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.ReadUserAsync(request.UserId),
            IdentitySyncPolicy.Read);

        // Somebody removed between the trigger and the dispatch. Finishing quietly is right: there is nothing
        // to reconcile, and failing would spend a retry budget discovering that repeatedly.
        if (!user.Found)
            return new UserSyncResult(Skipped: true, Status: "missing", Roles: 0);

        // Status first. Everything below writes to the account, and if this person has just been archived the
        // most useful thing to have done — should the run stop here — is to have closed it.
        await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.PushStatusAsync(user),
            IdentitySyncPolicy.Write);

        await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.PushProfileAsync(user),
            IdentitySyncPolicy.Write);

        await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.PushRolesAsync(user),
            IdentitySyncPolicy.Write);

        return new UserSyncResult(Skipped: false, user.Status, user.Roles.Count);
    }
}

/// <summary>
/// Creates the account an invitation implies, and sends the invitation.
/// </summary>
/// <remarks>
/// It is separate from the sync because it is the only one that provisions. There is no account yet, and the account
/// is created under the id the Orchestrator already minted (ADR007).
/// </remarks>
[Workflow]
public class UserProvisioningWorkflow
{
    [WorkflowRun]
    public async Task<ProvisioningResult> RunAsync(UserProvisioningRequest request)
    {
        var user = await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.ReadUserAsync(request.UserId),
            IdentitySyncPolicy.Read);

        if (!user.Found)
            return new ProvisioningResult(Created: false, Invited: false);

        // Somebody registered or seeded arrives Active — their account already exists, which is where their
        // identifier came from. Only an invitation has an account to create.
        if (!string.Equals(user.Status, "Invited", StringComparison.OrdinalIgnoreCase))
            return new ProvisioningResult(Created: false, Invited: false);

        var created = await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.ProvisionAccountAsync(user),
            IdentitySyncPolicy.Write);

        await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.PushRolesAsync(user),
            IdentitySyncPolicy.Write);

        // Re-read immediately before the one thing here that cannot be taken back.
        //
        // Triggers are never superseded: a person invited and archived two seconds later has a trigger for
        // each, and this run is the first one. Everything else it does converges — archiving after the fact
        // undoes it — but an email does not, and somebody who no longer works here should not receive an
        // invitation because a workflow read the world a moment too early.
        var current = await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.ReadUserAsync(request.UserId),
            IdentitySyncPolicy.Read);

        if (!current.Found || !string.Equals(current.Status, "Invited", StringComparison.OrdinalIgnoreCase))
            return new ProvisioningResult(created, Invited: false);

        await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.SendInvitationAsync(request.UserId),
            IdentitySyncPolicy.Write);

        return new ProvisioningResult(created, Invited: true);
    }
}

/// <summary>
/// Makes one role grant, in Identity, exactly what the Orchestrator says it grants.
/// </summary>
[Workflow]
public class RolePermissionsSyncWorkflow
{
    [WorkflowRun]
    public async Task<RoleSyncResult> RunAsync(RolePermissionsSyncRequest request)
    {
        var role = await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.ReadRoleAsync(request.RoleId),
            IdentitySyncPolicy.Read);

        if (role is null)
            return new RoleSyncResult(Skipped: true, Permissions: 0);

        await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.PushRoleAsync(role),
            IdentitySyncPolicy.Write);

        return new RoleSyncResult(Skipped: false, role.Permissions.Count);
    }
}

/// <summary>
/// Tells the Orchestrator that an invited person has signed in for the first time.
/// </summary>
/// <remarks>
/// The only sync that runs from Identity to the Orchestrator. Identity starts it from a trigger table of its own, so
/// the activation and its trigger commit together (see ADR007).
/// </remarks>
[Workflow]
public class UserActivationWorkflow
{
    [WorkflowRun]
    public async Task<ActivationResult> RunAsync(UserActivationRequest request)
    {
        var activated = await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.ActivateUserAsync(request.AccountId),
            IdentitySyncPolicy.Write);

        return new ActivationResult(activated);
    }
}

/// <summary>
/// Makes a team's machine exist in Identity as the Orchestrator holds it: client, key set, status, claims.
/// </summary>
/// <remarks>
/// One activity, not a read and a write as in the person's sync, so nothing a future credential carries can land in
/// workflow history. The keys are public halves. The confirmation names the key set's issue time, so a later key change
/// is not marked as held by Identity.
/// </remarks>
[Workflow]
public class ServiceAccountIdentitySyncWorkflow
{
    [WorkflowRun]
    public async Task<ServiceAccountSyncResult> RunAsync(ServiceAccountIdentitySyncRequest request) =>
        await Workflow.ExecuteActivityAsync(
            (IdentitySyncActivities activities) => activities.SyncServiceAccountAsync(request.ServiceAccountId),
            IdentitySyncPolicy.Write);
}
