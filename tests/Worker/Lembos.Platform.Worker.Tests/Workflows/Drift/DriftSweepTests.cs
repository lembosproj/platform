using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tests.Hosting;
using Lembos.Platform.Worker.Workflows.Drift;
using Lembos.Platform.Worker.Workflows.Drift.Configuration;
using Lembos.Platform.Worker.Workflows.Retention;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Tests.Workflows.Drift;

/// <summary>The drift sweep: served on its own queue, as the Drift Reconciler, and registered only where it is on (ADR005).</summary>
[TestClass]
public sealed class DriftSweepTests
{
    // Why: the schedule starts the sweep by workflow name on its queue, and nothing fails when no worker serves it — the
    // run waits in Temporal and no placement is ever checked.
    [TestMethod]
    public void TheSweep_IsServedOnTheDriftQueue()
    {
        using var factory = new PlatformWorkerFactory();

        var options = factory.Services.GetRequiredService<IOptionsMonitor<TemporalWorkerServiceOptions>>()
            .Get(new TemporalWorkerServiceOptionsBuilder(PlatformWorkflows.DriftQueue, new ServiceCollection())
                .ConfigureOptions().Name);

        Assert.Contains(definition => definition.Name == nameof(DriftSweepWorkflow), options.Workflows);
        Assert.Contains(definition => definition.Name == DriftSweepActivities.ListDue, options.Activities);
        Assert.Contains(definition => definition.Name == DriftSweepActivities.Start, options.Activities);
    }

    // Why: drift checks are removed by the execution queue's account, the one holding the retention permissions; served
    // anywhere else, the schedule's runs would wait for ever and an instance's Activity would grow without end.
    [TestMethod]
    public void TheRetentionSweep_IsServedOnTheExecutionQueue_AndAlwaysScheduled()
    {
        using var factory = new PlatformWorkerFactory();

        var options = factory.Services.GetRequiredService<IOptionsMonitor<TemporalWorkerServiceOptions>>()
            .Get(new TemporalWorkerServiceOptionsBuilder(PlatformWorkflows.ExecutionQueue, new ServiceCollection())
                .ConfigureOptions().Name);

        Assert.Contains(definition => definition.Name == nameof(DriftCheckRetentionWorkflow), options.Workflows);
        Assert.Contains(definition => definition.Name == DriftCheckRetentionActivities.Remove, options.Activities);
        Assert.IsTrue(DriftCheckRetentionWorkflow.Sweep().Enabled);
    }

    // Why: a zero interval is how an operator turns the sweep off; a negative one would make every placement due the
    // moment it was checked, and a sweep interval of zero is one Temporal refuses, so the schedule would never exist.
    [TestMethod]
    public void TheSweep_IsOnOnlyWithAnInterval_AndRefusesOneThatCannotBeScheduled()
    {
        Assert.IsFalse(new DriftSweepConfig().IsEnabled);
        Assert.IsTrue(new DriftSweepConfig { Interval = TimeSpan.FromHours(6) }.IsEnabled);
        Assert.IsEmpty(new DriftSweepConfig { Interval = TimeSpan.FromHours(6) }.Validate());
        Assert.HasCount(1, new DriftSweepConfig { Interval = TimeSpan.FromHours(-1) }.Validate());
        Assert.HasCount(1, new DriftSweepConfig { SweepInterval = TimeSpan.Zero }.Validate());
    }
}
