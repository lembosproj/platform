using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tools.Helm.Hosting;

/// <summary>Helm's tool work: the binary, a chart, a cluster to reach, and the executor that uses them.</summary>
internal static class HelmRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddHelm()
        {
            ToolServices.Register(context);

            context.ServiceCollection.AddScoped<HelmExecutor>();
        }
    }
}
