using Lembos.Core.Execution;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.WorkflowTriggers;
using Microsoft.AspNetCore.Identity;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>Activating an invited account, and telling the Orchestrator, as one commit.</summary>
/// <remarks>
/// One place for the three ways an invitation is accepted: the accept-invite page, a first interactive sign-in and the
/// password grant. The trigger is staged on the same <see cref="ApplicationDbContext"/> that <c>UserManager</c> saves
/// through, so both land in one <c>SaveChanges</c>. A person Active here and still Invited in the Orchestrator would
/// never be reconciled, because no further event is coming.
/// </remarks>
internal static class AccountActivation
{
    /// <summary>Marks <paramref name="account"/> active and records that the Orchestrator owes an activation.</summary>
    /// <returns>The result of the update, so a caller can report a failure the way it reports its others.</returns>
    public static async Task<IdentityResult> ActivateAsync(
        UserManager<ApplicationUser> userManager,
        IWorkflowTriggerWriter triggers,
        ApplicationUser account,
        string? correlationId = null)
    {
        if (account.Status is not UserStatus.Invited)
            return IdentityResult.Success;

        account.Status = UserStatus.Active;

        // Staged before the update, not after. UserManager.UpdateAsync is what calls SaveChanges, so a
        // trigger added afterwards would need a second save — and the gap between the two is exactly the
        // window this exists to close.
        triggers.Enqueue(Trigger(account.Id, correlationId));

        return await userManager.UpdateAsync(account);
    }

    private static WorkflowTrigger Trigger(Guid accountId, string? correlationId)
    {
        var argument = new UserActivationRequest(accountId);

        return WorkflowTrigger.Create(
            // The account is the aggregate, so a second activation cannot overtake the first. In practice
            // there is only ever one — the status guard above means a re-accepted invitation writes nothing.
            partitionKey: $"account-{accountId}",
            workflowType: PlatformWorkflows.UserActivation,
            workflowIdPrefix: "user-activation",
            taskQueue: PlatformWorkflows.IdentitySyncQueue,
            argument: argument,
            correlationId: correlationId);
    }
}
