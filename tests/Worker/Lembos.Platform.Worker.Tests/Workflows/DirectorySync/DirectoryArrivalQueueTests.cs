using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tests.Hosting;
using Lembos.Platform.Worker.Workflows.DirectorySync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>That what Identity's trigger names for an arrival at sign-in is served where it sends it (ADR010).</summary>
[TestClass]
public sealed class DirectoryArrivalQueueTests
{
    // Why: Identity writes the trigger by name and queue, and nothing fails when no worker serves them — the person is
    // signed in, and the Orchestrator never hears of them until the next read of the directory.
    [TestMethod]
    public void TheArrival_IsServedOnTheDirectorysQueue_AsItsSynchronizer()
    {
        using var factory = new PlatformWorkerFactory();

        var options = factory.Services.GetRequiredService<IOptionsMonitor<TemporalWorkerServiceOptions>>()
            .Get(new TemporalWorkerServiceOptionsBuilder(PlatformWorkflows.DirectorySyncQueue, new ServiceCollection())
                .ConfigureOptions().Name);

        Assert.Contains(definition => definition.Name == PlatformWorkflows.DirectoryArrival, options.Workflows);
        Assert.Contains(definition => definition.Name == DirectorySyncActivityNames.RegisterArrival, options.Activities);
        Assert.Contains(definition => definition.Name == DirectorySyncActivityNames.RequestRead, options.Activities);
    }
}
