using PreySense.Core.Diagnostics;

namespace PreySense.Tests;

[TestClass]
public class CpuOsReaderTests
{
    [TestMethod]
    public void TurboAndUtilityCanExceedNominalWithoutClaimingC0OrEffectiveClock()
    {
        var counters = new CpuOsInstances();
        counters.Add("_Total", false, 89);
        counters.Add("_Total", true, 156);
        counters.Add("0,0", true, 180);
        var reading = counters.Snapshot(new CpuOsReading(), 2500, 140);

        Assert.AreEqual(89d, reading.BusyPercent);
        Assert.AreEqual(140d, reading.UtilityPercent);
        Assert.AreEqual(3900d, reading.FrequencyMhz);
        Assert.AreEqual(4500d, reading.LogicalMhz[0]);
        Assert.IsNull(reading.EffectiveMhz);
        Assert.IsNull(reading.C0Percent);
    }

    [TestMethod]
    public void WildcardResultsJoinByNumericIdAndIgnoreNodeSubtotals()
    {
        var counters = new CpuOsInstances();
        counters.Add("0,10", false, 0);
        counters.Add("1,0", false, 80);
        counters.Add("0,2", false, 50);
        counters.Add("0,_Total", true, 120);
        counters.Add("0,2", true, 140);
        counters.Add("1,0", true, 100);
        counters.Add("0,10", true, null);

        var reading = counters.Snapshot(new CpuOsReading(), 2500, null);
        CollectionAssert.AreEqual(new double?[] { 50, 0, 80 }, reading.LogicalBusyPercent);
        CollectionAssert.AreEqual(new double?[] { 3500, null, 2500 }, reading.LogicalMhz);
        Assert.IsNull(reading.FrequencyMhz);
        Assert.IsNull(reading.BusyPercent);
    }

    [TestMethod]
    public void NewSamplePreservesIndicesAndPriorSnapshotWithoutReusingStaleValues()
    {
        var counters = new CpuOsInstances();
        var inventory = new CpuOsReading { MemoryModules = 2, MemoryTotalGiB = 32 };
        counters.Add("_Total", true, 150);
        counters.Add("0,0", true, 140);
        counters.Add("0,1", false, 77);
        var first = counters.Snapshot(inventory, 2500, 120);

        counters.Reset();
        counters.Add("0,1", false, 43);
        var second = counters.Snapshot(inventory, 2500, null);
        CollectionAssert.AreEqual(new double?[] { null, 43 }, second.LogicalBusyPercent);
        CollectionAssert.AreEqual(new double?[] { null, null }, second.LogicalMhz);
        Assert.IsNull(second.FrequencyMhz);
        Assert.AreEqual(2, second.MemoryModules);
        Assert.AreEqual(32, second.MemoryTotalGiB);
        Assert.AreEqual(3500d, first.LogicalMhz[0]);
        Assert.AreEqual(77d, first.LogicalBusyPercent[1]);
    }

    [TestMethod]
    public void MissingReferenceOrInvalidRateCannotProvideMeasuredFrequency()
    {
        var counters = new CpuOsInstances();
        counters.Add("_Total", true, 123);
        Assert.IsNull(counters.Snapshot(new CpuOsReading(), null, null).FrequencyMhz);
        foreach (double rate in new[] { 0, -1, double.NaN, double.PositiveInfinity, 1e9 })
        {
            counters.Add("_Total", true, rate);
            Assert.IsNull(counters.Snapshot(new CpuOsReading(), 2500, null).FrequencyMhz);
        }
    }

    [TestMethod]
    public void SmbiosSkipsStringsAndEmptySlotsAndStopsAtEndMarker()
    {
        byte[] table =
        [
            0, 4, 0, 0, 65, 66, 0, 67, 0, 0,
            .. MemoryDevice(8192), .. MemoryDevice(0), .. MemoryDevice(0x7FFF),
            127, 4, 0, 0, 0, 0, .. MemoryDevice(4096)
        ];
        Assert.AreEqual(2, CpuOsHardware.CountModules(table));
    }

    [TestMethod]
    public void SmbiosReturnsUnknownForMissingTruncatedOrIndeterminateDevices()
    {
        Assert.IsNull(CpuOsHardware.CountModules([]));
        Assert.IsNull(CpuOsHardware.CountModules(MemoryDevice(0)));
        Assert.IsNull(CpuOsHardware.CountModules([.. MemoryDevice(8192), .. MemoryDevice(0xFFFF)]));
        Assert.IsNull(CpuOsHardware.CountModules([.. MemoryDevice(8192), 17, 72, 0, 0]));
        Assert.IsNull(CpuOsHardware.CountModules(MemoryDevice(8192)[..^1]));
    }

    private static byte[] MemoryDevice(ushort size) =>
        [17, 14, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)size, (byte)(size >> 8), 0, 0];
}
