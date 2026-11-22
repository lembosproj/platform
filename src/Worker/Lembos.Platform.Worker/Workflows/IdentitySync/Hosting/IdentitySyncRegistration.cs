using Lembos.Platform.Worker.Hosting;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.IdentitySync.Hosting;

/// <summary>
/// Keeps sign-in accounts in agreement with the platform's record of its people.
/// </summary>
/// <remarks>It registers no schedule: the Orchestrator and Identity start its workflows by trigger (ADR007).</remarks>
internal static class IdentitySyncRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddIdentitySync()
        {
            context.Authenticate(
                context.ServiceCollection.AddHttpClient(
                    IdentitySyncActivities.IdentityClientName,
                    client => client.BaseAddress = new Uri(context.Services.IdentityInternal)));

            context.Worker
                .AddWorkflow<UserProvisioningWorkflow>()
                .AddWorkflow<UserIdentitySyncWorkflow>()
                .AddWorkflow<RolePermissionsSyncWorkflow>()
                .AddWorkflow<UserActivationWorkflow>()
                .AddWorkflow<ServiceAccountIdentitySyncWorkflow>()
                .AddScopedActivities<IdentitySyncActivities>();
        }
    }
}
