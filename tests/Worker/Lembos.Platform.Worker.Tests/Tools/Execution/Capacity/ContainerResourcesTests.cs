using Lembos.Platform.Worker.Tools.Execution.Capacity;

namespace Lembos.Platform.Worker.Tests.Tools.Execution.Capacity;

/// <summary>Reading the container's limits the way the kernel writes them.</summary>
[TestClass]
public class ContainerResourcesTests
{
    // Why: "max" is how cgroup v2 says unlimited, and reading it as a number would make every quota zero.
    [TestMethod]
    public void ACgroupV2CpuQuota_IsReadAsCores()
    {
        Assert.IsNull(ContainerResources.ParseCpuMax("max 100000\n"));
        Assert.AreEqual(2.0, ContainerResources.ParseCpuMax("200000 100000"));
        Assert.AreEqual(0.5, ContainerResources.ParseCpuMax("50000 100000"));
        Assert.IsNull(ContainerResources.ParseCpuMax("garbage"));
    }

    [TestMethod]
    public void TheUsageLine_IsFoundAmongTheOthers()
    {
        Assert.AreEqual(123456L, ContainerResources.ParseCpuStatUsageMicroseconds("usage_usec 123456\nuser_usec 100\nsystem_usec 23456\n"));
        Assert.IsNull(ContainerResources.ParseCpuStatUsageMicroseconds("user_usec 100\n"));
    }

    // Why: cgroup v1 spells unlimited as a number near the largest a signed 64-bit integer holds, and a
    // memory fraction against that is zero for ever — every run admitted, none held.
    [TestMethod]
    public void AMemoryLimit_DistinguishesALimitFromUnlimited()
    {
        Assert.IsNull(ContainerResources.ParseMemoryLimit("max"));
        Assert.IsNull(ContainerResources.ParseMemoryLimit("9223372036854771712"));
        Assert.AreEqual(2147483648L, ContainerResources.ParseMemoryLimit("2147483648\n"));
        Assert.IsNull(ContainerResources.ParseMemoryLimit(null));
    }

    // Why: wherever this runs, the probe must answer with fractions and a free-space figure for a directory
    // that exists — the fallbacks are what a developer's machine gets, and they must not throw.
    [TestMethod]
    public void OnThisMachine_TheProbeAnswersInRange()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lembos-capacity-tests", Guid.NewGuid().ToString("N"));
        var probe = new ContainerResources(directory, TimeProvider.System);

        var first = probe.Sample();
        Thread.Sleep(300);
        var second = probe.Sample();

        foreach (var sample in new[] { first, second })
        {
            Assert.IsTrue(sample.CpuUsage is >= 0 and <= 1, $"cpu {sample.CpuUsage}");
            Assert.IsTrue(sample.MemoryUsage is >= 0 and <= 1, $"memory {sample.MemoryUsage}");
            Assert.IsNotNull(sample.FreeDiskBytes);
            Assert.IsGreaterThan(0, sample.FreeDiskBytes.Value);
        }

        System.IO.Directory.Delete(directory, recursive: true);
    }
}
