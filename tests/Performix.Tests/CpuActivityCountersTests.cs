using System.Diagnostics;
using PreySense.Core.Diagnostics;
using Point = PreySense.Core.Diagnostics.CpuActivityCounters.Point;

namespace PreySense.Tests;

[TestClass]
public sealed class CpuActivityCountersTests
{
    private static readonly long Second = Stopwatch.Frequency;

    private static Point[] Snapshot(long tick, ulong actual, ulong reference) =>
        Enumerable.Repeat(new Point(tick, actual, reference), 16).ToArray();

    [TestMethod]
    public void PreemptionDropsTheWholePairAndAllowsOnlyOneRetry()
    {
        var times = new Queue<long>([0, Second / 100, Second, Second + 2]);
        var reads = new List<ulong>();
        ulong? Read(ulong id) { reads.Add(id); return (ulong)reads.Count; }
        Assert.IsTrue(CpuActivityCounters.TryReadPair(Read, times.Dequeue, out var point));
        CollectionAssert.AreEqual(new ulong[] { 0xE8, 0xE7, 0xE8, 0xE7 }, reads);
        Assert.AreEqual(new Point(Second + 1, 3, 4), point);

        times = new([0, Second, Second, 2 * Second]);
        reads.Clear();
        Assert.IsFalse(CpuActivityCounters.TryReadPair(Read, times.Dequeue, out point));
        Assert.HasCount(4, reads);
        Assert.AreEqual(default(Point), point);
    }

    [TestMethod]
    public void InvalidRegistersDoNotTriggerRepeatedHardwareReads()
    {
        foreach (ulong? value in new ulong?[] { null, 0, ulong.MaxValue })
        {
            int count = 0;
            ulong? Read(ulong id) { count++; return id == 0xE7 ? value : 1; }
            Assert.IsFalse(CpuActivityCounters.TryReadPair(Read, () => 1, out _));
            Assert.AreEqual(2, count);
        }
    }

    [TestMethod]
    public void BusyAndEffectiveRatesDifferDuringIdleTime()
    {
        var previous = Snapshot(Second, 1, 1);
        var current = Snapshot(3 * Second, 3_900_000_001, 2_500_000_001);
        var rates = CpuActivityCounters.Measure(previous, current);
        Assert.IsNotNull(rates);
        Assert.AreEqual(3900d, rates.BusyMhz, 0.001);
        Assert.AreEqual(1950d, rates.EffectiveMhz, 0.001);
        Assert.AreEqual(50d, rates.C0Percent, 0.001);
    }

    [TestMethod]
    public void AggregateWeightsActiveTimeAndNormalizesEachInterval()
    {
        var previous = Snapshot(Second, 1, 1);
        var current = Snapshot(2 * Second, 4_000_000_001, 2_500_000_001);
        for (int i = 8; i < 16; i++) current[i] = new(3 * Second, 2_200_000_001, 2_500_000_001);
        var rates = CpuActivityCounters.Measure(previous, current);
        Assert.IsNotNull(rates);
        Assert.AreEqual(3400d, rates.BusyMhz, 0.001);
        Assert.AreEqual(2550d, rates.EffectiveMhz, 0.001);
        Assert.AreEqual(75d, rates.C0Percent, 0.001);
    }

    [TestMethod]
    public void RejectsPartialResetFrozenImplausibleAndStaleIntervals()
    {
        var previous = Snapshot(Second, 99, 99);
        var current = Snapshot(2 * Second, 3_900_000_099, 2_500_000_099);
        Assert.IsNull(CpuActivityCounters.Measure(previous.AsSpan(1), current));
        Assert.IsNull(CpuActivityCounters.Measure(previous, current.AsSpan(1)));
        foreach (var invalid in new Point[]
        {
            new(Second, 999, 999), new(9 * Second, 999, 999), new(Second + Second / 10, 999, 999),
            new(2 * Second, 98, 100), new(2 * Second, 100, 99),
            new(2 * Second, 3_900_000_099, 3_000_000_099), new(2 * Second, 6_000_000_099, 2_500_000_099)
        })
        {
            current[11] = invalid;
            Assert.IsNull(CpuActivityCounters.Measure(previous, current));
        }
        Assert.IsNull(CpuActivityCounters.Measure(previous, Snapshot(2 * Second, 1099, 1099)));
    }

    [TestMethod]
    public void CsvMaintainsColumnOrderAndSeparatesCounterRatesFromWindows()
    {
        var cold = new CpuDiagnosticSample(default, new() { FrequencyMhz = 3910 }, new(), new(), false);
        var good = cold with { Msr = new() { Activity = new CpuActivity(3900, 1950, 50) } };
        var lines = CpuDiagnosticSession.FormatCsv([cold, good]).Split('\n');
        var header = lines[0].TrimEnd().Split(',');
        var blank = lines[1].TrimEnd().Split(',');
        var values = lines[2].TrimEnd().Split(',');
        Assert.HasCount(header.Length, values);
        Assert.HasCount(header.Length, blank);
        Assert.AreEqual("3910", values[3]);
        Assert.AreEqual("1950", values[4]);
        Assert.AreEqual("50", values[5]);
        Assert.AreEqual("XTU_BootCache_mV", header[^2]);
        Assert.AreEqual("HardwareBusyMHz", header[^1]);
        Assert.AreEqual("3900", values[^1]);
        Assert.AreEqual("", blank[4]);
        Assert.AreEqual("", blank[5]);
        Assert.AreEqual("", blank[^1]);
    }
}
