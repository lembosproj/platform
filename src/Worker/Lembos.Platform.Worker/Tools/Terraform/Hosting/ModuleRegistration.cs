using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

namespace Lembos.Platform.Worker.Tools.Terraform.Hosting;

/// <summary>
/// Registers what a module tool needs: the binaries, the provider cache and the executor that uses them.
/// </summary>
internal static class ModuleRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddModuleTools()
        {
            ToolServices.Register(context);

            // Singleton: holds no state between passes; each activity assembles its own workspace.
            context.ServiceCollection.AddSingleton<StateBackendBootstrap>();
            context.ServiceCollection.AddSingleton<AzureStateStorageSetup>();
            context.ServiceCollection.AddSingleton<GcsStateBucketSetup>();

            // Unauthenticated as far as the platform is concerned: Azure and Google are somebody else's hosts, and each
            // call carries only the run's own token.
            context.ServiceCollection.AddHttpClient(AzureStateStorageSetup.HttpClientName);
            context.ServiceCollection.AddHttpClient(GcsStateBucketSetup.HttpClientName);
            context.ServiceCollection.AddSingleton<OrchestratorStateAddress>();
            context.ServiceCollection.AddScoped<ModuleExecutor>();
        }
    }
}
