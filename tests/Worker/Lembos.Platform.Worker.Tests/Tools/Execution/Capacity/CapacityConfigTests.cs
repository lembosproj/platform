using Lembos.Platform.Worker.Tools.Execution.Configuration;

namespace Lembos.Platform.Worker.Tests.Tools.Execution.Capacity;

[TestClass]
public class CapacityConfigTests
{
    // Why: the defaults are what a clean checkout runs with; a validator that refuses them is found by the
    // first person to start the worker.
    [TestMethod]
    public void TheDefaults_AreValid()
    {
        Assert.IsEmpty(new CapacityConfig().Validate());
        Assert.IsEmpty(new WorkspaceConfig().Validate());
    }

    // Why: a target over one can never be reached, which reads as a worker that never holds; the message
    // names the key so the fix is a line in a values file.
    [TestMethod]
    public void ATargetOutsideTheFraction_IsRefusedByKey()
    {
        var config = new CapacityConfig { TargetCpuUsage = 1.5, TargetMemoryUsage = 0 };

        var failures = config.Validate().ToList();

        Assert.HasCount(2, failures);
        Assert.Contains("Tools:Capacity:TargetCpuUsage", failures[0]);
        Assert.Contains("Tools:Capacity:TargetMemoryUsage", failures[1]);
    }

    [TestMethod]
    public void NegativeDiskAndDelay_AreRefused()
    {
        var config = new CapacityConfig
        {
            MinimumFreeDiskMegabytes = -1,
            ReservedDiskPerStepMegabytes = -1,
            RampDelay = TimeSpan.FromSeconds(-1)
        };

        Assert.HasCount(3, config.Validate().ToList());
    }

    // Why: a retention of nothing re-downloads every provider on every run; the message says so.
    [TestMethod]
    public void ARetentionOfNothing_IsRefused()
    {
        var failure = new WorkspaceConfig { CacheRetention = TimeSpan.Zero }.Validate().Single();

        Assert.Contains("Tools:Workspace:CacheRetention", failure);
    }
}
