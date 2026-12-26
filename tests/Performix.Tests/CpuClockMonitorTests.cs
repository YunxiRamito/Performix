using PreySense.Core.Services;

namespace PreySense.Tests;

[TestClass]
public class CpuClockMonitorTests
{
    [TestMethod]
    public void PowerInfoDuringWarmup_DoesNotClaimAnActiveFrequency()
    {
        var sample = CpuClockMonitor.CreateSnapshot(null, 2496);
        Assert.AreEqual(2496, sample.PerformanceMhz);
        Assert.IsNull(sample.ActiveMhz);
        Assert.IsNull(sample.EffectiveMhz);
    }

    [TestMethod]
    [DataRow(3910)]
    [DataRow(2496)]
    [DataRow(1200)]
    public void ValidPerformanceCounter_TakesPrecedenceOverPowerInfo(int measuredMhz)
    {
        var sample = CpuClockMonitor.CreateSnapshot(measuredMhz, 2496);
        Assert.AreEqual(measuredMhz, sample.PerformanceMhz);
        Assert.AreEqual(measuredMhz, sample.ActiveMhz);
        Assert.IsNull(sample.EffectiveMhz);
    }

    [TestMethod]
    public void UnavailableSources_ReturnEmptySnapshot() =>
        Assert.AreEqual(default(CpuClockSnapshot), CpuClockMonitor.CreateSnapshot(null, null));
}
