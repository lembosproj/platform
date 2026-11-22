using Lembos.Core.Execution;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.WorkflowTriggers;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// What a directory member's first sign-in owes: the Orchestrator's record of them, and a read of the directory for
/// their roles (ADR010).
/// </summary>
/// <remarks>
/// A trigger committed with the account, as an activation is (see <see cref="AccountActivation"/>), because no later
/// event would tell the Orchestrator about the account.
/// </remarks>
internal static class DirectoryArrival
{
    public static WorkflowTrigger Trigger(ApplicationUser account, string? correlationId = null) =>
        WorkflowTrigger.Create(
            partitionKey: $"account-{account.Id}",
            workflowType: PlatformWorkflows.DirectoryArrival,
            workflowIdPrefix: "directory-arrival",
            // The directory's own queue, served as its synchronizer, which is what may register people.
            taskQueue: PlatformWorkflows.DirectorySyncQueue,
            argument: new DirectoryArrivalRequest(account.Id, account.DisplayName, account.Email!),
            correlationId: correlationId);
}
